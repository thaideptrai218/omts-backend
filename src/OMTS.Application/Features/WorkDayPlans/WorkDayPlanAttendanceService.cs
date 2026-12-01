using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// Điểm danh theo kế hoạch ngày làm (owner decision of 29/11/2026), in place of the employee's own QR code of LABOR-07 on the Mini App: the person in charge of the
/// plan, or the Owner, chooses to show a QR code for the check-in or for the check-out of the day; each confirmed person of the plan scans it in the employee app.
/// The time is recorded as LABOR-04 records it: today only, not in a locked pay period, the two times in order, a check-in only once the plan has its people.
/// The person in charge also records it by hand for a person who cannot scan.
/// </summary>
public sealed class WorkDayPlanAttendanceService(
    IWorkDayPlanRepository plans,
    IWorkAssignmentRepository assignments,
    WorkDayPlanAccess access,
    WorkDayPlanViews views,
    AttendanceRecordingService recording,
    IPlanAttendanceCodes codes,
    IEmployeeRepository employees,
    ICurrentEmployee currentEmployee,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string CheckInAction = "CheckIn";
    public const string CheckOutAction = "CheckOut";

    /// <summary>The field a scan of a code that is not one of a plan, or no longer current, names.</summary>
    public const string CodeField = "QR code";

    /// <summary>The field a scan, or a time recorded by hand, names for a person who is not confirmed on the plan.</summary>
    public const string MemberField = "Plan member";

    /// <summary>
    /// A new code for <paramref name="action"/> (<c>CheckIn</c> or <c>CheckOut</c>), for the person in charge of the plan or the Owner, on the day of a plan that is locked ("Đã chốt") or has started. 400 on Action for
    /// another action, on Date (today only) on another day, 409 MSG-GEN-09 <c>PLAN_NOT_LOCKED</c> on a plan not locked yet, <c>PLAN_CLOSED</c> on a plan that is over. A plan short of people is no reason to refuse.
    /// </summary>
    public async Task<Result<PlanAttendanceCodeView>> IssueCodeAsync(Guid planId, string? action, CancellationToken cancellationToken)
    {
        if (IsCheckIn(action) is not { } isCheckIn)
        {
            return AppError.Invalid("Action");
        }

        var (plan, refused) = await LoadForPersonInChargeAsync(planId, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var code = codes.Issue(plan!.Id, isCheckIn);
        return new PlanAttendanceCodeView(plan.Id, plan.Code, ActionName(isCheckIn), code.Code, code.ExpiresAt, (int)IPlanAttendanceCodes.Lifetime.TotalSeconds);
    }

    /// <summary>
    /// The caller scanned a code: the check-in or the check-out it stands for is recorded for the caller, who must be a confirmed person of its plan. The caller is the
    /// employee of the employee app token, or the employee profile linked to the account of the Mini App (Employee.AccountId); 403 for an account with no profile.
    /// 400 MSG-LABOR-13 on QR code for a code that is not genuine or has expired, 400 on Plan member for a person not confirmed on the plan; 409 STILL_CHECKED_IN for a check-in while the person has not checked out of
    /// another plan, WRONG_PLAN for a check-out scanned on a plan other than the one checked in; the rules of LABOR-04 answer as there.
    /// </summary>
    public async Task<Result<PlanAttendanceScanned>> ScanAsync(ScanPlanAttendance entry, CancellationToken cancellationToken)
    {
        if (await CallerEmployeeAsync(cancellationToken) is not { } employeeId)
        {
            return AppError.Forbidden;
        }

        if (codes.Read(entry.Code) is not { } content || await plans.GetForEditAsync(content.PlanId, cancellationToken) is not { } plan)
        {
            return NotRecognized;
        }

        if (ClosedRefusal(plan) is { } closed)
        {
            return closed;
        }

        var member = plan.Members.FirstOrDefault(m => m.EmployeeId == employeeId && m.IsConfirmed);
        if (await AssignmentOfAsync(member, cancellationToken) is not { } assignment)
        {
            return AppError.Invalid(MemberField, "You are not a confirmed person of this work-day plan.");
        }

        // A plan with a work shift takes the check-in by its code only inside the check-in window of the shift; a check-out and a time recorded by hand are never refused for it.
        if (content.IsCheckIn && WorkShiftRules.CheckInRefusal(plan, timeProvider.GetUtcNow()) is { } outside)
        {
            return outside;
        }

        var recorded = await recording.RecordOnPlanAsync(assignment, content.IsCheckIn, AttendanceMethod.PlanCode, cancellationToken);
        if (!recorded.IsSuccess)
        {
            return recorded.Error!;
        }

        var (attendance, message, recordedAt) = recorded.Value!;
        var at = recordedAt ?? (content.IsCheckIn ? attendance.CheckInAt!.Value : attendance.CheckOutAt!.Value);
        return new PlanAttendanceScanned(plan.Id, plan.Code, ActionName(content.IsCheckIn), at, message.Text, message.Code, WorkDayPlanRules.ShortWarning(plan));
    }

    /// <summary>
    /// The person in charge of the plan, or the Owner, records the check-in or the check-out of a confirmed person by hand (Manual), for a person who cannot scan. Answers
    /// the plan, with the times of its people.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> RecordForMemberAsync(Guid planId, Guid memberId, bool isCheckIn, CancellationToken cancellationToken)
    {
        var (plan, refused) = await LoadForPersonInChargeAsync(planId, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var member = plan!.Members.FirstOrDefault(m => m.Id == memberId);
        if (member is null)
        {
            return AppError.NotFound;
        }

        if (await AssignmentOfAsync(member.IsConfirmed ? member : null, cancellationToken) is not { } assignment)
        {
            return AppError.Invalid(MemberField, "The person is not confirmed on this work-day plan.");
        }

        var recorded = await recording.RecordOnPlanAsync(assignment, isCheckIn, AttendanceMethod.Manual, cancellationToken);
        return recorded.IsSuccess ? await views.DetailAsync(plan, cancellationToken) : recorded.Error!;
    }

    private async Task<Guid?> CallerEmployeeAsync(CancellationToken cancellationToken) =>
        currentEmployee.EmployeeId
        ?? (currentUser.AccountId is { } accountId ? (await employees.GetByAccountIdAsync(accountId, cancellationToken))?.Id : null);

    private static AppError NotRecognized => new(ErrorKind.Validation, WorkMessages.QrCodeNotRecognized, new Dictionary<string, object?> { ["field"] = CodeField });

    private static string ActionName(bool isCheckIn) => isCheckIn ? CheckInAction : CheckOutAction;

    private static bool? IsCheckIn(string? action) =>
        string.Equals(action, CheckInAction, StringComparison.OrdinalIgnoreCase) ? true
        : string.Equals(action, CheckOutAction, StringComparison.OrdinalIgnoreCase) ? false
        : null;

    // The plan for its person in charge or the Owner: another caller who sees the plan gets 403, one who does not see it 404.
    private async Task<(WorkDayPlan? Plan, AppError? Refused)> LoadForPersonInChargeAsync(Guid planId, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null)
        {
            return (null, AppError.Forbidden);
        }

        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null)
        {
            return (null, AppError.NotFound);
        }

        if (!WorkDayPlanAccess.MayTakeAttendance(who, plan))
        {
            return (null, WorkDayPlanAccess.MaySee(who, plan) ? AppError.Forbidden : AppError.NotFound);
        }

        return (plan, ClosedRefusal(plan));
    }

    // Attendance is taken on the day of the plan, once its team is locked ("Đã chốt") or it has started; being short of people does not matter.
    private AppError? ClosedRefusal(WorkDayPlan plan) =>
        plan.WorkDate != timeProvider.Today() ? AppError.Invalid("Date (today only)")
        : WorkDayPlanAccess.TakesAttendance(plan.Status) ? null
        : WorkDayPlanRules.AcceptsPeople(plan.Status)
            ? WorkDayPlanStaffingService.Refused($"Kế hoạch {plan.Code} chưa chốt lịch nên chưa chấm công được. Người phụ trách cần bấm Chốt lịch trước.", WorkDayPlanGateRules.PlanNotLocked)
            : AppError.Conflict(UserMessages.WrongStatus("Work day plan", plan.Status.ToString()));

    private async Task<WorkAssignment?> AssignmentOfAsync(WorkDayPlanMember? member, CancellationToken cancellationToken) =>
        member?.WorkAssignmentId is { } id ? await assignments.GetAsync(id, cancellationToken) : null;
}
