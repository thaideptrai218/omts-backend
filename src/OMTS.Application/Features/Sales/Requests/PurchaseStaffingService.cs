using OMTS.Application.Features.Notifications;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Employees;
using OMTS.Application.Features.Sales.Requests.Dtos;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using S = OMTS.Domain.Constants.StatusIds.PurchaseRequest;

namespace OMTS.Application.Features.Sales.Requests;

/// <summary>
/// Kế hoạch nhân công của đơn theo lồng (quyết định 25/11/2026, trở lại quyết định 31/10/2026 thay cho "phân công ngay" ngày 24/11/2026):
/// Chủ HTX giao kế hoạch ngày làm cho chính mình hoặc một Quản lý vùng (Quản lý vùng nhận hoặc từ chối); người phụ trách mời nhân viên,
/// đơn sang "Chờ nhân viên"; mỗi nhân viên đồng ý hoặc từ chối ca. Đủ người đồng ý thì Chủ HTX mới nhận đơn được, lúc đó ca thành phân công;
/// không đủ thì người phụ trách mời thêm hoặc Chủ HTX từ chối đơn. Đơn gửi trong 24-25/11 có ca đã ghi là đồng ý và đã phân công vẫn nhận được.
/// Quyết định 29/11/2026: Chủ HTX cũng nhận được đơn chưa có kế hoạch, rồi mới lập kế hoạch thu hàu cho đơn đã nhận. Lời mời của đơn đã nhận
/// không đổi trạng thái đơn; người đồng ý ca được phân công ngay, vì không còn bước nhận đơn để chốt ca.
/// </summary>
public sealed class PurchaseStaffingService(
    IPurchaseRequestRepository requests, IWorkAssignmentRepository assignments, IAttendanceRepository attendances,
    IEmployeeRequestRepository employeeRequests, IAccountRepository accounts,
    ICurrentUser user, PermissionService permissions, RowVersionGuard versions, IStatusCatalog statuses,
    AuditLogService audit, INotificationDispatcher notifications, IUnitOfWork uow, TimeProvider clock,
    IWorkDayPlanRepository plans, WorkPlanAccessService planAccess, IEmployeeRepository employeeProfiles, EmployeeCallerAccess employeeCallers)
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime);
    private async Task<bool> IsOwnerAsync(CancellationToken ct) => user.AccountId is { } id &&
        (await permissions.GetAccessAsync(id, ct))?.IsCooperativeOwner == true;

    /// <summary>Đơn đã có kế hoạch ngày làm trước khi được trả lời: nhận đơn phải đủ người đồng ý ca (quyết định 25/11/2026).</summary>
    public async Task<bool> IsPlannedAsync(PurchaseRequest row, CancellationToken ct) => await plans.ForPurchaseAsync(row.Id, ct) is not null;

    /// <summary>Số lồng tối đa của kế hoạch: số lồng đã nhận khi đơn đã nhận, số lồng đặt mua khi đơn còn chờ trả lời.</summary>
    public static int MaxPlannedCages(PurchaseRequest row) => row.StatusId == S.Accepted ? row.AcceptedCages ?? 0 : row.RequestedCages;

    public async Task<Result<IReadOnlyList<StaffingEmployeeOption>>> EmployeesAsync(DateOnly day, CancellationToken ct, Guid? purchaseRequestId = null)
    {
        if (purchaseRequestId is { } orderId)
        {
            var plan = await plans.ForPurchaseAsync(orderId, ct);
            if (plan is null)
            {
                // The Owner may inspect available staff before preparing the request's work plan.
                if (!await IsOwnerAsync(ct)) return AppError.Forbidden;
                if (await requests.GetAsync(orderId, ct) is null) return AppError.NotFound;
            }
            else if (!await planAccess.CanAssignAsync(plan, ct) || plan.WorkDate != day) return AppError.Forbidden;
        }
        else if (!await IsOwnerAsync(ct)) return AppError.Forbidden;
        if (day == default || day < Today) return AppError.Invalid("Work date");
        var result = new List<StaffingEmployeeOption>();
        foreach (var e in await requests.StaffingEmployeesAsync((await employeeCallers.GetAsync(ct)).VisibleZoneIds, ct))
        {
            var reason = await UnavailableAsync(e, day, purchaseRequestId, ct);
            result.Add(new(e.Id, e.FullName, reason is null, reason));
        }
        return Result<IReadOnlyList<StaffingEmployeeOption>>.Success(result);
    }

    public async Task<Result<IReadOnlyList<PurchaseShiftInvitationView>>> InvitationsAsync(Guid id, CancellationToken ct)
    {
        var plan = await plans.ForPurchaseAsync(id, ct);
        if (!await IsOwnerAsync(ct) && (plan is null || !await planAccess.CanViewAsync(plan, ct))) return AppError.Forbidden;
        var row = await requests.GetAsync(id, ct);
        if (row is null) return AppError.NotFound;
        return Result<IReadOnlyList<PurchaseShiftInvitationView>>.Success(row.ShiftInvitations.OrderBy(i => i.CreatedAt)
            .Select(i => new PurchaseShiftInvitationView(i.Id, i.EmployeeId, i.Employee.FullName, i.Approved, i.Reason, i.RespondedAt)).ToList());
    }

    public async Task<Result<PurchaseStaffingView>> PlanAsync(Guid id, PlanPurchaseStaffing input, CancellationToken ct)
    {
        var plan = await plans.ForPurchaseAsync(id, ct);
        if (plan is null) return AppError.Invalid("Work plan required");
        if (!await planAccess.CanAssignAsync(plan, ct)) return AppError.Forbidden;
        if (plan.Raft.StatusId != StatusIds.Usage.InUse || plan.Raft.Zone.StatusId != StatusIds.Usage.InUse || plan.JobType.StatusId != StatusIds.Usage.InUse)
            return AppError.Invalid("Work plan");
        var row = await requests.GetAsync(id, ct);
        if (row is null) return AppError.NotFound;
        if (row.StatusId is not (S.AwaitingResponse or S.AwaitingStaff or S.Accepted)) return AppError.Invalid("Purchase request status");
        if (await versions.CheckAsync(row, input.RowVersion, ct) is { } stale) return stale;
        if (input.Cages <= 0 || input.Cages > MaxPlannedCages(row) || input.CagesPerEmployeePerDay <= 0)
            return AppError.Invalid("Staffing capacity");
        if (input.WorkDate == default || input.WorkDate < Today || input.PickupDate < input.WorkDate)
            return AppError.Invalid("Work date");
        if (input.EmployeeIds is null || input.EmployeeIds.Count is < 1 or > 100 ||
            input.EmployeeIds.Distinct().Count() != input.EmployeeIds.Count || input.Note?.Length > 500)
            return AppError.Invalid("Shift invitations");
        // Giữ nguyên nội dung đã được nhân viên đọc; có thể mời thêm người thay vì sửa ca đã gửi.
        if (row.WorkDate is not null && (row.WorkDate != input.WorkDate || row.PlannedCages != input.Cages ||
            row.PlannedPickupDate != input.PickupDate || row.CagesPerEmployeePerDay != input.CagesPerEmployeePerDay ||
            row.StaffingNote != input.Note?.Trim())) return AppError.Invalid("Staffing plan already sent");
        var existingIds = row.ShiftInvitations.Select(i => i.EmployeeId).ToHashSet();
        var newIds = input.EmployeeIds.Where(e => !existingIds.Contains(e)).ToHashSet();
        if (row.ShiftInvitations.Count + newIds.Count > 100) return AppError.Invalid("Shift invitations");
        var employees = (await requests.StaffingEmployeesAsync((await employeeCallers.GetAsync(ct)).VisibleZoneIds, ct)).Where(e => newIds.Contains(e.Id)).ToList();
        if (employees.Count != newIds.Count) return AppError.Invalid("Employee");
        foreach (var e in employees)
            if (await UnavailableAsync(e, input.WorkDate, row.Id, ct) is not null) return AppError.Invalid("Employee unavailable");
        row.PlannedCages = input.Cages; row.WorkDate = input.WorkDate; row.PlannedPickupDate = input.PickupDate;
        row.CagesPerEmployeePerDay = input.CagesPerEmployeePerDay; row.StaffingNote = input.Note?.Trim();
        // Mỗi người được mời phải đồng ý hoặc từ chối ca; đơn chờ nhân viên cho tới khi Chủ HTX nhận (đủ người) hoặc từ chối đơn.
        // Đơn đã nhận (quyết định 29/11/2026) giữ trạng thái Đã nhận: lời mời chỉ còn là việc của kế hoạch thu hàu.
        if (row.StatusId != S.Accepted) row.StatusId = S.AwaitingStaff;
        foreach (var e in employees)
        {
            var invite = new PurchaseShiftInvitation { PurchaseRequestId = row.Id, PurchaseRequest = row, EmployeeId = e.Id, Employee = e };
            requests.AddInvitation(invite);
            // EF cập nhật navigation; thêm rõ ràng để adapter khác cũng trả đúng tiến độ.
            if (!row.ShiftInvitations.Contains(invite)) row.ShiftInvitations.Add(invite);
            await notifications.NotifyAsync([e.AccountId!.Value], "PURCHASE_SHIFT_INVITED", "Mời xác nhận ca làm",
                $"{row.Code}: {row.PlannedCages} lồng, ngày {row.WorkDate:dd/MM/yyyy}, bè {plan.Raft.Code}. Vui lòng đồng ý hoặc từ chối ca.",
                nameof(PurchaseRequest), row.Code, false, ct, row.Id);
        }
        if (employees.Count > 0)
        {
            uow.MarkChanged(plan);
            uow.MarkChanged(row);
            audit.Record(new AuditEntry("PurchaseRequest.StaffInvited", nameof(PurchaseRequest))
            { RecordId = row.Id, RecordCode = row.Code, After = new { row.PlannedCages, row.WorkDate, row.CagesPerEmployeePerDay, EmployeeIds = newIds } });
            await uow.SaveChangesAsync(ct);
        }
        return Summary(row)!;
    }

    public async Task<Result<IReadOnlyList<MyPurchaseShiftView>>> MineAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from == default || to < from || to.DayNumber - from.DayNumber > 62) return AppError.Invalid("Work date");
        var employee = user.AccountId is { } id ? await employeeProfiles.GetByAccountIdAsync(id, ct) : null;
        if (employee is null) return AppError.Forbidden;
        return Result<IReadOnlyList<MyPurchaseShiftView>>.Success((await requests.EmployeeInvitationsAsync(employee.Id, from, to, ct)).Select(MyView).ToList());
    }

    public async Task<Result<MyPurchaseShiftView>> RespondAsync(Guid id, RespondPurchaseShift input, CancellationToken ct)
    {
        var employee = user.AccountId is { } accountId ? await employeeProfiles.GetByAccountIdAsync(accountId, ct) : null;
        if (employee is null) return AppError.Forbidden;
        var invite = await requests.InvitationAsync(id, ct);
        if (invite is null) return AppError.NotFound;
        if (invite.EmployeeId != employee.Id) return AppError.Forbidden;
        var row = invite.PurchaseRequest;
        // Đơn đã nhận (quyết định 29/11/2026) vẫn nhận câu trả lời cho lời mời của kế hoạch thu hàu lập sau khi nhận đơn.
        if (row.StatusId is not (S.AwaitingStaff or S.Accepted) || row.WorkDate < Today) return AppError.Invalid("Purchase request status");
        var accepted = row.StatusId == S.Accepted;
        var plan = await plans.ForPurchaseAsync(row.Id, ct);
        if (accepted && plan is null) return AppError.Invalid("Purchase request status");
        // Retry cùng phản hồi không gửi thông báo hoặc chiếm ca lần thứ hai.
        if (invite.Approved is not null)
            return invite.Approved == input.Approved && invite.Reason == input.Reason?.Trim()
                ? MyView(invite) : AppError.AlreadyExists("Shift already answered", invite.Id);
        // Đơn đã nhận mà kế hoạch đã đủ người: lời mời còn lại đã đóng, như lúc nhận đơn đã đủ người.
        if (accepted && Summary(row)!.HasEnoughStaff) return AppError.Invalid("Purchase request status");
        if (await versions.CheckAsync(invite, input.RowVersion, ct) is { } stale) return stale;
        if (input.Reason?.Length > 500 || (!input.Approved && string.IsNullOrWhiteSpace(input.Reason))) return AppError.Invalid("Response");
        if (input.Approved)
        {
            if (Summary(row)!.HasEnoughStaff) return AppError.Invalid("Staffing already sufficient");
            if (await UnavailableAsync(invite.Employee, row.WorkDate!.Value, row.Id, ct) is not null) return AppError.Invalid("Employee unavailable");
        }
        invite.Approved = input.Approved; invite.Reason = input.Reason?.Trim(); invite.RespondedAt = clock.GetUtcNow();
        invite.ReservedWorkDate = input.Approved ? row.WorkDate : null;
        if (input.Approved) uow.MarkChanged(invite.Employee);
        // Đơn đã nhận không còn bước nhận đơn để chốt ca: người đồng ý được phân công ngay trên bè, loại việc và ngày của kế hoạch.
        if (input.Approved && accepted)
        {
            await CreateAssignmentAsync(row, plan!, invite.EmployeeId, plan!.ResponsibleAccountId, ct);
            uow.MarkChanged(plan);
        }
        // Cùng sửa parent để hai phản hồi cuối/nhận đơn/hủy không vượt qua nhau với dữ liệu cũ.
        uow.MarkChanged(row);
        audit.Record(new AuditEntry("PurchaseShift.Responded", nameof(PurchaseShiftInvitation))
        { RecordId = invite.Id, RecordCode = row.Code, After = new { invite.Approved, invite.Reason, row.WorkDate } });
        var summary = Summary(row)!;
        var progress = summary.HasEnoughStaff
            ? accepted
                ? $"Đã đủ {summary.ApprovedEmployees}/{summary.RequiredEmployees} người cho kế hoạch thu hàu."
                : $"Đã đủ {summary.ApprovedEmployees}/{summary.RequiredEmployees} người, Chủ HTX có thể nhận đơn."
            : $"Mới có {summary.ApprovedEmployees}/{summary.RequiredEmployees} người đồng ý.";
        var body = $"{row.Code}: {invite.Employee.FullName} {(input.Approved ? "đồng ý" : "từ chối")}. {progress} {invite.Reason}".TrimEnd();
        var ownerIds = await accounts.ListActiveOwnerIdsAsync(ct);
        await notifications.NotifyAsync(ownerIds, "PURCHASE_SHIFT_RESPONDED", "Nhân viên phản hồi ca làm", body,
            nameof(PurchaseRequest), row.Code, false, ct, row.Id);
        if (plan is not null && !ownerIds.Contains(plan.ResponsibleAccountId))
            await notifications.NotifyAsync([plan.ResponsibleAccountId], "WORK_PLAN_STAFF_RESPONDED", "Nhân viên phản hồi ca làm", body,
                nameof(WorkDayPlan), plan.Id.ToString(), false, ct, plan.Id);
        // Kế hoạch của đơn đã nhận vừa đủ người: lời mời chưa trả lời không trả lời được nữa, báo để người đó khỏi giữ ngày.
        if (accepted && input.Approved && summary.HasEnoughStaff)
        {
            var unanswered = (await requests.GetAsync(row.Id, ct))!.ShiftInvitations.Where(i => i.Approved is null)
                .Select(i => i.Employee.AccountId).OfType<Guid>().Distinct().ToList();
            if (unanswered.Count > 0)
                await notifications.NotifyAsync(unanswered, "PURCHASE_SHIFT_CLOSED", "Ca làm đã đóng",
                    $"{row.Code}: kế hoạch thu hàu đã đủ người, không cần trả lời lời mời ca ngày {row.WorkDate:dd/MM/yyyy} nữa.",
                    nameof(PurchaseRequest), row.Code, false, ct, row.Id);
        }
        await uow.SaveChangesAsync(ct);
        return MyView(invite);
    }

    public async Task<AppError?> ValidateAcceptanceAsync(PurchaseRequest row, int? cages, DateOnly? pickup, CancellationToken ct)
    {
        // Chỉ nhận đơn khi đủ nhân viên đã đồng ý ca (quyết định 25/11/2026). Đơn "Chờ phản hồi" mà ca đã thành phân công ngay
        // theo luồng 24-25/11 cũng được tính: các ca đó đã ghi là đồng ý.
        if (row.StatusId is not (S.AwaitingResponse or S.AwaitingStaff) || Summary(row) is not { HasEnoughStaff: true })
            return AppError.Invalid("Insufficient approved staff");
        if (row.PlannedCages != cages || row.PlannedPickupDate != pickup || row.WorkDate < Today) return AppError.Invalid("Staffing plan mismatch");
        var plan = await plans.ForPurchaseAsync(row.Id, ct);
        if (plan?.Approved != true || plan.WorkDate != row.WorkDate || plan.ResponsibleAccount.StatusId != StatusIds.Account.Active)
            return AppError.Invalid("Plan responsible");
        var responsibleAccess = await permissions.GetAccessAsync(plan.ResponsibleAccountId, ct);
        if (responsibleAccess is null ||
            !responsibleAccess.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, plan.Raft.ZoneId) ||
            !responsibleAccess.Allows(PermissionFunctions.WorkAssignments, PermissionAction.View, PermissionScope.ZoneScoped, plan.Raft.ZoneId))
            return AppError.Invalid("Plan responsible");
        if (plan.Raft.StatusId != StatusIds.Usage.InUse || plan.Raft.Zone.StatusId != StatusIds.Usage.InUse || plan.JobType.StatusId != StatusIds.Usage.InUse)
            return AppError.Invalid("Work plan");
        // Người đã đồng ý có thể được duyệt nghỉ, bị khóa tài khoản, nghỉ việc hoặc nhận việc khác trong ngày sau khi đồng ý. Ca đã là
        // phân công của kế hoạch này (luồng 24-25/11) thì không kiểm tra lại.
        var assigned = (await PlannedAssignmentsAsync(row, plan, ct)).Select(a => a.EmployeeId).ToHashSet();
        foreach (var invite in row.ShiftInvitations.Where(i => i.Approved == true && i.ReservedWorkDate == row.WorkDate && !assigned.Contains(i.EmployeeId)))
            if (await UnavailableAsync(invite.Employee, row.WorkDate!.Value, row.Id, ct) is not null) return AppError.Invalid("Employee unavailable");
        return null;
    }

    /// <summary>
    /// Nhận đơn: mỗi nhân viên đã đồng ý ca có phân công đầu ngày của LABOR-02 (OMTS-132) trên bè, loại việc và ngày của kế hoạch, lưu cùng câu trả lời
    /// của Chủ HTX. Không tạo trùng phân công đã có (đơn theo luồng 24-25/11 đã có phân công từ lúc chọn nhân viên).
    /// </summary>
    public async Task ActivateAssignmentsAsync(PurchaseRequest row, CancellationToken ct)
    {
        var plan = (await plans.ForPurchaseAsync(row.Id, ct))!;
        // The Owner who accepts assigns the work; without a caller (a job of the system) the planner of the work day plan does.
        var owner = user.AccountId ?? plan.CreatorAccountId;
        var reserved = row.ShiftInvitations.Where(i => i.Approved == true && i.ReservedWorkDate == row.WorkDate).Select(i => i.EmployeeId).ToList();
        var existing = (await PlannedAssignmentsAsync(row, plan, ct)).Select(a => a.EmployeeId).ToHashSet();
        foreach (var employeeId in reserved.Where(id => !existing.Contains(id)))
            await CreateAssignmentAsync(row, plan, employeeId, owner, ct);
        uow.MarkChanged(plan);
    }

    /// <summary>
    /// Phân công đầu ngày của LABOR-02 (OMTS-132) trên bè, loại việc và ngày của kế hoạch. Vùng của bè thêm vào vùng làm việc của nhân viên chưa có, như LABOR-02 bước 9.
    /// </summary>
    /// <summary>A seasonal worker has no fixed working zone (decision of 25/11/2026), so the zone of the work does not join the profile.</summary>
    private bool IsSeasonalWorker(Employee profile) =>
        OMTS.Domain.Entities.Labor.EmployeeTypePeriod.TypeOn(profile.TypePeriods, DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)).DateTime)) == OMTS.Domain.Enums.EmployeeType.SeasonalWorker;

    private async Task CreateAssignmentAsync(PurchaseRequest row, WorkDayPlan plan, Guid employeeId, Guid assignedBy, CancellationToken ct)
    {
        var assignment = new WorkAssignment
        {
            EmployeeId = employeeId, Date = plan.WorkDate, RaftId = plan.RaftId, ZoneId = plan.Raft.ZoneId, JobTypeId = plan.JobTypeId, AssignedByAccountId = assignedBy,
        };
        assignments.Add(assignment);
        var profile = (await employeeProfiles.GetForEditAsync(employeeId, ct))!;
        if (!profile.WorkingZones.Any(w => w.ZoneId == plan.Raft.ZoneId) && !IsSeasonalWorker(profile))
        {
            employeeProfiles.AddWorkingZone(new EmployeeWorkingZone { EmployeeId = employeeId, ZoneId = plan.Raft.ZoneId });
            uow.MarkChanged(profile);
        }

        audit.Record(new AuditEntry("WorkAssignment.Created", nameof(WorkAssignment))
        {
            RecordId = assignment.Id, RecordCode = profile.Code, ZoneId = plan.Raft.ZoneId,
            After = new { assignment.EmployeeId, assignment.Date, assignment.RaftId, assignment.JobTypeId, PurchaseRequest = row.Code },
        });
    }

    /// <summary>Các phân công mà việc nhận đơn đã tạo: phân công đầu ngày của người đã đồng ý ca, trên đúng bè và loại việc của kế hoạch.</summary>
    private async Task<IReadOnlyList<WorkAssignment>> PlannedAssignmentsAsync(PurchaseRequest row, WorkDayPlan plan, CancellationToken ct)
    {
        var ids = row.ShiftInvitations.Where(i => i.Approved == true && i.ReservedWorkDate == plan.WorkDate).Select(i => i.EmployeeId).ToList();
        return ids.Count == 0
            ? []
            : (await assignments.ListOfEmployeesAsync(ids, plan.WorkDate, ct))
                .Where(a => a.StartsAt is null && a.RaftId == plan.RaftId && a.JobTypeId == plan.JobTypeId).ToList();
    }

    /// <summary>Đơn chỉ hủy được khi chưa ai vào hoặc ra ca theo phân công của nó: LABOR-02.2 chỉ bỏ phân công trước khi vào ca.</summary>
    public async Task<AppError?> CanReleaseAsync(PurchaseRequest row, CancellationToken ct)
    {
        var plan = await plans.ForPurchaseAsync(row.Id, ct);
        if (plan is null) return null;
        foreach (var assignment in await PlannedAssignmentsAsync(row, plan, ct))
            if (await attendances.GetAsync(assignment.EmployeeId, assignment.Date, ct) is { CheckInAt: not null } or { CheckOutAt: not null })
                return AppError.Invalid("Attendance already recorded");
        return null;
    }

    public async Task ReleaseAsync(PurchaseRequest row, CancellationToken ct)
    {
        var plan = await plans.ForPurchaseAsync(row.Id, ct);
        if (plan is not null)
        {
            // Bỏ các phân công của đơn khi chưa vào ca (LABOR-02.2); CanReleaseAsync đã chặn đơn có người vào ca.
            foreach (var assignment in await PlannedAssignmentsAsync(row, plan, ct))
            {
                assignments.Remove(assignment);
                audit.Record(new AuditEntry("WorkAssignment.Removed", nameof(WorkAssignment))
                {
                    RecordId = assignment.Id, ZoneId = plan.Raft.ZoneId,
                    Before = new { assignment.EmployeeId, assignment.Date, assignment.RaftId, assignment.JobTypeId, PurchaseRequest = row.Code },
                });
            }

            uow.MarkChanged(plan);
        }
        foreach (var i in row.ShiftInvitations) i.ReservedWorkDate = null;
        var recipients = row.ShiftInvitations.Select(i => i.Employee.AccountId).OfType<Guid>().Distinct().ToList();
        if (recipients.Count > 0)
            await notifications.NotifyAsync(recipients, "PURCHASE_SHIFT_CLOSED", "Ca làm đã đóng",
                $"{row.Code}: đơn đã {(row.StatusId == S.Cancelled ? "hủy" : "bị từ chối")}, không còn giữ ca ngày {row.WorkDate:dd/MM/yyyy}.",
                nameof(PurchaseRequest), row.Code, false, ct, row.Id);
    }

    private async Task<string?> UnavailableAsync(Employee employee, DateOnly day, Guid? exceptRequestId, CancellationToken ct)
    {
        if (employee.StatusId != StatusIds.Employee.Working || employee.Account is not { StatusId: StatusIds.Account.Active, SubjectType: SubjectType.Staff })
            return "Chưa có tài khoản nhân viên đang hoạt động";
        if ((await employeeRequests.ListApprovedLeaveAsync([employee.Id], day, ct)).Count > 0) return "Đã được duyệt nghỉ phép";
        if (await requests.HasShiftReservationAsync(employee.Id, day, exceptRequestId, ct)) return "Đã đồng ý ca của đơn khác";
        if (await assignments.FindFirstAsync(employee.Id, day, ct) is not null) return "Đã có phân công trong ngày";
        return null;
    }

    public static PurchaseStaffingView? Summary(PurchaseRequest row)
    {
        if (row.PlannedCages is not { } cages || row.WorkDate is not { } day || row.PlannedPickupDate is not { } pickup || row.CagesPerEmployeePerDay is not > 0) return null;
        var capacity = row.CagesPerEmployeePerDay.Value;
        var required = 1 + (cages - 1) / capacity;
        var approved = row.ShiftInvitations.Count(i => i.Approved == true && i.ReservedWorkDate == day);
        return new(cages, day, pickup, capacity, required, row.ShiftInvitations.Count, approved,
            row.ShiftInvitations.Count(i => i.Approved == false), row.ShiftInvitations.Count(i => i.Approved is null), approved >= required, row.StaffingNote);
    }

    private MyPurchaseShiftView MyView(PurchaseShiftInvitation invite)
    {
        var row = invite.PurchaseRequest; var s = Summary(row)!;
        return new(invite.Id, row.Id, row.Code, row.ProductName, s.Cages, s.WorkDate, s.PickupDate,
            s.RequiredEmployees, s.ApprovedEmployees, invite.Approved, invite.Reason, s.Note, statuses.CodeOf(row.StatusId),
            row.StatusId is (S.AwaitingStaff or S.Accepted) && invite.Approved is null && s.WorkDate >= Today && !s.HasEnoughStaff,
            RowVersionGuard.Encode(invite.RowVersion));
    }
}
