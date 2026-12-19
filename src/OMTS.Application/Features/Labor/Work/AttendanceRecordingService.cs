using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor.Work;

/// <summary>
/// LABOR-04: a Zone Manager records one check-in when work starts at the raft and one check-out when it ends, by the attendance QR code
/// of the employee or by hand, for today (BR-LABOR-06); a Staff employee is checked in from the staff list; the start time of a crew can
/// be entered with a reason. Each time keeps its recording method. A check-out without a check-in is saved and the day stays incomplete.
/// Nothing is recorded in a pay period whose payroll is Finalized (BR-LABOR-13).
/// </summary>
public sealed class AttendanceRecordingService(
    IWorkAssignmentRepository assignments,
    IAttendanceRepository attendances,
    IWorkEmployeeReader employeeReader,
    IEmployeeRequestRepository requests,
    IWorkDayPlanRepository workPlans,
    WorkDayPlanGates planGates,
    ZoneAccessGuard zones,
    PayPeriodLock payPeriods,
    IAttendanceQrCodes qrCodes,
    IStatusCatalog statusCatalog,
    ICurrentUser currentUser,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private const int MaxCrew = 100;

    /// <summary>LABOR-04.0: the check-in of the employee of an assignment of today, on the raft of the assignment.</summary>
    public Task<Result<AssignmentView>> CheckInAsync(Guid assignmentId, RecordAttendanceRequest request, CancellationToken cancellationToken) =>
        RecordAssignedAsync(assignmentId, request, isCheckIn: true, cancellationToken);

    /// <summary>LABOR-04.1 and LABOR-04.6: the check-out; without a check-in it is saved and answers MSG-LABOR-12.</summary>
    public Task<Result<AssignmentView>> CheckOutAsync(Guid assignmentId, RecordAttendanceRequest request, CancellationToken cancellationToken) =>
        RecordAssignedAsync(assignmentId, request, isCheckIn: false, cancellationToken);

    /// <summary>LABOR-04.7: the check-in of a Staff employee, who needs no work assignment.</summary>
    public Task<Result<StaffAttendanceView>> StaffCheckInAsync(Guid employeeId, RecordAttendanceRequest request, CancellationToken cancellationToken) =>
        RecordStaffAsync(employeeId, request, isCheckIn: true, cancellationToken);

    public Task<Result<StaffAttendanceView>> StaffCheckOutAsync(Guid employeeId, RecordAttendanceRequest request, CancellationToken cancellationToken) =>
        RecordStaffAsync(employeeId, request, isCheckIn: false, cancellationToken);

    private async Task<Result<AssignmentView>> RecordAssignedAsync(Guid assignmentId, RecordAttendanceRequest request, bool isCheckIn, CancellationToken cancellationToken)
    {
        var assignment = await assignments.GetAsync(assignmentId, cancellationToken);
        if (assignment is null)
        {
            return AppError.NotFound;
        }

        // The row names the first job period of the day; the worker may have been moved since. Attendance belongs to the zone of the CURRENT period, so that is the zone checked (a1 to a3 of the
        // review of 13/11/2026), the same period the crew start reads.
        var periods = await assignments.ListOfEmployeesAsync([assignment.EmployeeId], assignment.Date, cancellationToken);
        var dayRecord = await attendances.GetAsync(assignment.EmployeeId, assignment.Date, cancellationToken);
        var current = (dayRecord?.CheckInAt is null ? ToStart(periods, WorkRules.Now(timeProvider)) : WorkPeriods.Counted(dayRecord, periods).LastOrDefault()) ?? assignment;
        var currentZone = current.ZoneId;
        if (!await zones.AllowsAsync(PermissionFunctions.Attendance, PermissionAction.Create, currentZone, cancellationToken))
        {
            return AppError.Forbidden;
        }

        var today = timeProvider.Today();
        // A night shift (L2): yesterday's row can still be checked out, up to 18 hours after its check-in. The day worked stays the day of the check-in.
        var day = assignment.Date;
        if (day != today && !await IsOpenOvernightShiftAsync(assignment, isCheckIn, today, cancellationToken))
        {
            return AppError.Invalid("Date (today only)");
        }

        // A field job is checked in only on a work-day plan that has its people (409 with a reasonCode); a check-out is never refused.
        if (isCheckIn && await planGates.CheckInAsync([current], cancellationToken) is { } noPlan)
        {
            return noPlan;
        }

        var employee = (await employeeReader.GetForWorkAsync([assignment.EmployeeId], cancellationToken))[0];
        var recorded = await RecordAsync(employee, day, isCheckIn, request, currentZone, cancellationToken);
        if (!recorded.IsSuccess)
        {
            return recorded.Error!;
        }

        var row = (await RowsAsync([employee.Id], day, cancellationToken))[0];
        return row with { Message = recorded.Value!.Message.Text, MessageCode = recorded.Value.Message.Code };
    }

    /// <summary>
    /// A check-in or a check-out of the person of <paramref name="assignment"/> on a work-day plan (owner decision of 29/11/2026): <see cref="AttendanceMethod.PlanCode"/> when
    /// the person scanned the code of the plan in the Mini App, <see cref="AttendanceMethod.Manual"/> when the person in charge recorded it. The caller checked the plan,
    /// its day and the person; the rules of a check-in or check-out (the plan has its people for a check-in, the pay period, the two times in order) are those of LABOR-04.
    /// </summary>
    internal async Task<Result<RecordedTime>> RecordOnPlanAsync(WorkAssignment assignment, bool isCheckIn, AttendanceMethod method, CancellationToken cancellationToken, string? reason = null)
    {
        // The assignment is the person's place on this plan: a person may be on several plans of the day, each checked in and out on its own, one after the other.
        if (isCheckIn && await planGates.CheckInAsync([assignment], cancellationToken) is { } noPlan)
        {
            return noPlan;
        }

        var employee = (await employeeReader.GetForWorkAsync([assignment.EmployeeId], cancellationToken))[0];
        if (assignment.WorkDayPlanId is { } planId)
        {
            var record = await attendances.GetAsync(employee.Id, assignment.Date, cancellationToken);
            if (record?.CheckInAt is not null)
            {
                var periods = await assignments.ListOfEmployeesAsync([employee.Id], assignment.Date, cancellationToken);
                var ordered = WorkPeriods.Ordered(periods);
                var session = WorkPeriods.SessionPlanOf(record, ordered);
                var sessionRow = ordered.LastOrDefault(p => p.WorkDayPlanId == session);
                if (isCheckIn && session != planId)
                {
                    if (record.CheckOutAt is null)
                    {
                        return StillCheckedIn(employee, sessionRow?.WorkDayPlan?.Code, session);
                    }

                    return await StartNextSessionAsync(employee, assignment, record, ordered, sessionRow, cancellationToken);
                }

                if (!isCheckIn && record.CheckOutAt is null && session is not null && session != planId)
                {
                    return WorkDayPlanStaffingService.Refused(
                        $"Bạn đang chấm công ở kế hoạch {sessionRow?.WorkDayPlan?.Code ?? "khác"}. Hãy quét mã ra của kế hoạch đó.", "WRONG_PLAN");
                }
            }
        }

        return await RecordAsync(employee, assignment.Date, isCheckIn, new RecordAttendanceRequest(null), assignment.ZoneId, cancellationToken, method: method, reason: reason, planId: assignment.WorkDayPlanId);
    }

    /// <summary>
    /// A person who checked out of one plan checks in on another plan of the same day: the earlier plan's period ends at the check-out, the check-out is cleared, and the period of the new plan starts now, so the time
    /// between the two is not paid (the same as an employee assigned again after checking out). The first check-in of the day stays. Saves.
    /// </summary>
    private async Task<Result<RecordedTime>> StartNextSessionAsync(
        Employee employee, WorkAssignment target, Attendance record, List<WorkAssignment> periods, WorkAssignment? previous, CancellationToken cancellationToken)
    {
        if (!WorkRules.IsEmployedOn(employee, target.Date))
        {
            return AppError.NotUsableChoice($"Employee {employee.FullName}", statusCatalog.DisplayNameOf(StatusIds.Employee.Left), "Employee");
        }

        if (await payPeriods.CheckAsync(target.Date, cancellationToken) is { } locked)
        {
            return locked;
        }

        var time = WorkRules.Now(timeProvider);
        var before = Snapshot(record);
        var started = WorkPeriods.Started(record, periods);
        previous ??= started.LastOrDefault();
        if (previous is not null)
        {
            previous.EndsAt ??= record.CheckOutAt;
        }

        if (started.Any(p => p.Id == target.Id))
        {
            // Back on a plan worked earlier today: that session keeps its times, this one is a period of its own.
            assignments.Add(new WorkAssignment
            {
                EmployeeId = target.EmployeeId, Date = target.Date, RaftId = target.RaftId, ZoneId = target.ZoneId, JobTypeId = target.JobTypeId, WorkDayPlanId = target.WorkDayPlanId, StartsAt = time,
                AssignedByAccountId = target.AssignedByAccountId,
            });
            WorkPeriods.PushBehind(time, periods.Except(started));
        }
        else
        {
            WorkPeriods.Start(periods.FirstOrDefault(p => p.Id == target.Id) ?? target, time, record, periods);
        }

        (record.CheckOutAt, record.CheckOutMethod, record.CheckOutRecordedByAccountId, record.CheckOutReason) = (null, null, null, null);
        record.SessionPlanId = target.WorkDayPlanId;
        unitOfWork.MarkChanged(record);
        audit.Record(new AuditEntry("Attendance.Reopened", nameof(Attendance))
        {
            RecordId = record.Id, RecordCode = employee.Code, ZoneId = target.ZoneId, Before = before, After = Snapshot(record), Reason = "Checked in on another work-day plan after checking out.",
        });
        await StartPlansAsync(target.WorkDayPlanId is { } planId ? [planId] : [], cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new RecordedTime(record, UserMessages.Saved($"Check-in of {employee.FullName} at {BusinessClock.Format(time)[..5]}"), time);
    }

    /// <summary>409 STILL_CHECKED_IN: the person has not checked out of the plan they are on, so they cannot check in on another.</summary>
    private static AppError StillCheckedIn(Employee employee, string? planCode, Guid? planId) => WorkDayPlanStaffingService.Refused(
        planCode is null
            ? "Bạn chưa chấm công ra việc đang làm. Quét mã ra trước hoặc báo người phụ trách."
            : $"Bạn chưa chấm công ra {planCode}. Quét mã ra trước hoặc báo người phụ trách.",
        "STILL_CHECKED_IN",
        new Dictionary<string, object?> { ["employeeId"] = employee.Id, ["workDayPlanId"] = planId, ["workDayPlanCode"] = planCode });

    private async Task<bool> IsOpenOvernightShiftAsync(WorkAssignment assignment, bool isCheckIn, DateOnly today, CancellationToken cancellationToken)
    {
        if (isCheckIn || assignment.Date != today.AddDays(-1))
        {
            return false;
        }

        var record = await attendances.GetAsync(assignment.EmployeeId, assignment.Date, cancellationToken);
        return record?.CheckInAt is { } checkIn && WorkRules.Now(timeProvider) - checkIn <= WorkRules.MaxShift;
    }

    private async Task<Result<StaffAttendanceView>> RecordStaffAsync(Guid employeeId, RecordAttendanceRequest request, bool isCheckIn, CancellationToken cancellationToken)
    {
        var employee = (await employeeReader.GetForWorkAsync([employeeId], cancellationToken)).FirstOrDefault();
        if (employee is null)
        {
            return AppError.NotFound;
        }

        var permitted = await zones.PermittedZonesAsync(PermissionFunctions.Attendance, PermissionAction.Create, cancellationToken);
        var zone = employee.WorkingZones.Select(w => w.ZoneId).FirstOrDefault(permitted.Allows);
        if (zone == Guid.Empty && !permitted.AllZones)
        {
            return AppError.Forbidden;
        }

        var today = timeProvider.Today();
        // A seasonal worker is checked in only with work assigned that day, because the job type sets the pay (BR-LABOR-06).
        if (WorkRules.TypeOn(employee, today) != EmployeeType.Staff)
        {
            return AppError.Invalid("Employee");
        }

        var recorded = await RecordAsync(employee, today, isCheckIn, request, zone == Guid.Empty ? null : zone, cancellationToken);
        if (!recorded.IsSuccess)
        {
            return recorded.Error!;
        }

        var record = recorded.Value!.Attendance;
        var leave = (await requests.ListApprovedLeaveAsync([employee.Id], today, cancellationToken)).Count > 0;
        return new StaffAttendanceView(employee.Id, employee.FullName, employee.Code, today, record.CheckInAt, record.CheckOutAt, record.IsComplete, leave)
        {
            Message = recorded.Value.Message.Text, MessageCode = recorded.Value.Message.Code,
        };
    }

    /// <summary>
    /// LABOR-04.8: the check-in of the selected members of a raft's crew at the start time entered, with the reason, because the Zone
    /// Manager was not at the raft when it started. All or none.
    /// </summary>
    public async Task<Result<IReadOnlyList<AssignmentView>>> CrewStartAsync(CrewStartRequest request, CancellationToken cancellationToken)
    {
        var today = timeProvider.Today();
        var now = WorkRules.Now(timeProvider);
        var check = new FieldCheck();
        // A crew works on a raft, or in a zone when it has no raft (nursery): exactly one of the two is sent.
        var onZone = request.RaftId is null && request.ZoneId is { } z && z != Guid.Empty;
        check.Check(onZone || request.RaftId is { } r && r != Guid.Empty, "Raft");
        var reason = check.Required(request.Reason, "Reason", WorkRules.MaxReason);
        var startsAt = WorkRules.ParseTime(request.StartTime) is { } time ? WorkRules.At(today, time) : (DateTimeOffset?)null;
        check.Check(startsAt is { } s && s <= now, "Start time");
        var ids = request.EmployeeIds ?? [];
        check.Check(ids.Count is >= 1 and <= MaxCrew && ids.Distinct().Count() == ids.Count && ids.All(i => i != Guid.Empty), "Employees");
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        var raftId = request.RaftId;
        var crew = await assignments.ListOfEmployeesAsync(ids, today, cancellationToken);
        var onRaft = crew.GroupBy(p => p.EmployeeId)
            .Where(g => ToStart(g.ToList(), startsAt!.Value) is { } last
                && (onZone ? last.RaftId is null && last.ZoneId == request.ZoneId : last.RaftId == raftId))
            .Select(g => g.Key).ToHashSet();
        if (ids.Any(i => !onRaft.Contains(i)))
        {
            return AppError.Invalid("Employees");
        }

        var zoneId = onZone ? request.ZoneId!.Value : crew.First(p => p.RaftId == raftId).ZoneId;
        if (!await zones.AllowsAsync(PermissionFunctions.Attendance, PermissionAction.Create, zoneId, cancellationToken))
        {
            return AppError.Forbidden;
        }

        // The crew starts only when every person is on a work-day plan that has its people: all or none, as the check-in is.
        var latest = crew.GroupBy(p => p.EmployeeId).Select(g => ToStart(g.ToList(), startsAt!.Value)!).ToList();
        if (await planGates.CheckInAsync(latest, cancellationToken) is { } noPlan)
        {
            return noPlan;
        }

        var people = await employeeReader.GetForWorkAsync(ids, cancellationToken);
        foreach (var employee in people.OrderBy(e => e.FullName))
        {
            var recorded = await RecordAsync(
                employee, today, isCheckIn: true, new RecordAttendanceRequest(null), zoneId, cancellationToken,
                at: startsAt, method: AttendanceMethod.CrewStart, reason: reason, save: false);
            if (!recorded.IsSuccess)
            {
                return recorded.Error!;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<IReadOnlyList<AssignmentView>>.Success(await RowsAsync(ids, today, cancellationToken));
    }

    /// <summary>
    /// The shared rules of one check-in or check-out of <paramref name="day"/> (today): the employee is Employed, the pay period is not
    /// locked, a QR code is the employee's and current, the time is not recorded already and keeps the two in order.
    /// </summary>
    private async Task<Result<RecordedTime>> RecordAsync(
        Employee employee, DateOnly day, bool isCheckIn, RecordAttendanceRequest request, Guid? zoneId, CancellationToken cancellationToken,
        DateTimeOffset? at = null, AttendanceMethod? method = null, string? reason = null, bool save = true, Guid? planId = null)
    {
        if (!WorkRules.IsEmployedOn(employee, day))
        {
            return AppError.NotUsableChoice($"Employee {employee.FullName}", statusCatalog.DisplayNameOf(StatusIds.Employee.Left), "Employee");
        }

        if (method is null)
        {
            if (string.IsNullOrWhiteSpace(request.QrCode))
            {
                method = AttendanceMethod.Manual;
            }
            else if (qrCodes.Read(request.QrCode) == employee.Id)
            {
                method = AttendanceMethod.QrCode;
            }
            else
            {
                return new AppError(ErrorKind.Validation, WorkMessages.QrCodeNotRecognized, new Dictionary<string, object?> { ["field"] = "QR code" });
            }
        }

        if (await payPeriods.CheckAsync(day, cancellationToken) is { } locked)
        {
            return locked;
        }

        var time = at ?? WorkRules.Now(timeProvider);
        var record = await attendances.GetAsync(employee.Id, day, cancellationToken);
        var account = currentUser.AccountId ?? throw new InvalidOperationException("Attendance is recorded by a logged-in user.");
        if (isCheckIn && record?.CheckInAt is { } checkIn)
        {
            return Recorded(employee, "check-in", checkIn);
        }

        if (!isCheckIn && record?.CheckOutAt is { } checkOut)
        {
            return Recorded(employee, "check-out", checkOut);
        }

        // The two times stay in order: a check-in after a check-out, or the other way round, is not what happened.
        if (isCheckIn ? record?.CheckOutAt <= time : record?.CheckInAt > time)
        {
            return AppError.Invalid(isCheckIn ? "Check-in" : "Check-out");
        }

        // Nothing starts a plan that is not locked: not this check-in, not a crew start, whoever records it.
        if (isCheckIn && await NotOpenPlanAsync(planId is { } startedPlan ? [startedPlan] : await PlanCoveringAsync(employee.Id, day, time, cancellationToken), cancellationToken) is { } notLocked)
        {
            return notLocked;
        }

        var before = record is null ? null : Snapshot(record);
        if (record is null)
        {
            record = new Attendance { EmployeeId = employee.Id, Date = day };
            attendances.Add(record);
        }

        if (isCheckIn)
        {
            // The plan the person starts on: the one named, else the one that covers the time.
            var periods = await assignments.ListOfEmployeesAsync([employee.Id], day, cancellationToken);
            var startedOn = planId is { } named ? WorkPeriods.Ordered(periods).FirstOrDefault(p => p.WorkDayPlanId == named) : ToStart(periods, time);
            if (startedOn?.WorkDayPlanId is not null)
            {
                WorkPeriods.Start(startedOn, time, record, periods);
            }

            (record.CheckInAt, record.CheckInMethod, record.CheckInRecordedByAccountId, record.CheckInReason) = (time, method, account, reason);
            record.SessionPlanId = planId ?? startedOn?.WorkDayPlanId;
        }
        else
        {
            (record.CheckOutAt, record.CheckOutMethod, record.CheckOutRecordedByAccountId, record.CheckOutReason) = (time, method, account, reason);
        }

        audit.Record(new AuditEntry(isCheckIn ? "Attendance.CheckedIn" : "Attendance.CheckedOut", nameof(Attendance))
        {
            RecordId = record.Id, RecordCode = employee.Code, ZoneId = zoneId, Before = before, After = Snapshot(record), Reason = reason,
        });
        if (isCheckIn)
        {
            await StartPlansAsync(record.SessionPlanId is { } onPlan ? [onPlan] : [], cancellationToken);
        }

        if (save)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var name = isCheckIn ? "Check-in" : "Check-out";
        var message = !isCheckIn && record.CheckInAt is null
            ? WorkMessages.CheckOutWithoutCheckIn(employee.FullName, time)
            : UserMessages.Saved($"{name} of {employee.FullName} at {BusinessClock.Format(time)[..5]}");
        return new RecordedTime(record, message);
    }

    /// <summary>
    /// The plan of the assignment that covers <paramref name="at"/>: the last job period that starts at or before it, else the first assignment of the day (a check-in before every start belongs to the first). A
    /// check-in that names no plan starts and is checked against this plan, not against the latest one of the day, which may be a later plan of the person.
    /// </summary>
    internal async Task<IReadOnlyList<Guid>> PlanCoveringAsync(Guid employeeId, DateOnly day, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var periods = await assignments.ListOfEmployeesAsync([employeeId], day, cancellationToken);
        return ToStart(periods, at)?.WorkDayPlanId is { } planId ? [planId] : [];
    }

    /// <summary>The period a check-in at <paramref name="at"/> starts: the one that covers the time among the plans that are not over, else among all.</summary>
    internal static WorkAssignment? ToStart(IReadOnlyCollection<WorkAssignment> periods, DateTimeOffset at) =>
        WorkPeriods.Covering(periods.Where(p => p.WorkDayPlan is not { } plan || !WorkDayPlanRules.IsOver(plan)), at) ?? WorkPeriods.Covering(periods, at);

    /// <summary>409 PLAN_NOT_LOCKED for the first of these plans that is still Staffing or Ready (a check-in would start it), PLAN_CLOSED for a completed one; null when none is.</summary>
    private async Task<AppError?> NotOpenPlanAsync(IReadOnlyList<Guid> planIds, CancellationToken cancellationToken)
    {
        foreach (var planId in planIds)
        {
            var plan = await workPlans.GetForEditAsync(planId, cancellationToken);
            if (plan is { Status: WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready })
            {
                return WorkDayPlanGateRules.NotLocked(plan);
            }

            if (plan is { Status: WorkDayPlanStatus.Completed })
            {
                return WorkDayPlanStaffingService.Refused(
                    $"Kế hoạch {plan.Code} đã hoàn thành nên không chấm vào được nữa. Nếu người này đã làm, hãy ghi giờ trong Bảng chấm công.", WorkDayPlanGateRules.PlanClosed,
                    new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id });
            }
        }

        return null;
    }

    /// <summary>The first check-in of a person on a locked work-day plan starts the plan: Locked becomes InProgress. Nothing is saved.</summary>
    private async Task StartPlansAsync(IReadOnlyList<Guid> planIds, CancellationToken cancellationToken)
    {
        foreach (var planId in planIds)
        {
            if (await workPlans.GetForEditAsync(planId, cancellationToken) is not { Status: WorkDayPlanStatus.Locked } plan)
            {
                continue;
            }

            var from = plan.Status;
            plan.Status = WorkDayPlanStatus.InProgress;
            unitOfWork.MarkChanged(plan);
            audit.Record(new AuditEntry("WorkDayPlan.StatusChanged", nameof(WorkDayPlan))
            {
                RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { Status = from.ToString() }, After = new { Status = plan.Status.ToString() },
                Reason = "First check-in on the plan.",
            });
        }
    }

    private static AppError Recorded(Employee employee, string what, DateTimeOffset time) => AppError.Conflict(
        WorkMessages.AlreadyRecorded(employee.FullName, what, time), new Dictionary<string, object?> { ["employeeId"] = employee.Id });

    private async Task<IReadOnlyList<AssignmentView>> RowsAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly day, CancellationToken cancellationToken)
    {
        var periods = await assignments.ListOfEmployeesAsync(employeeIds, day, cancellationToken);
        var attended = (await attendances.ListOfEmployeesAsync(employeeIds, day, cancellationToken)).ToDictionary(a => a.EmployeeId);
        var leave = (await requests.ListApprovedLeaveAsync(employeeIds, day, cancellationToken)).Select(l => l.EmployeeId).ToHashSet();
        return WorkRules.Rows(periods, attended, leave);
    }

    private static object Snapshot(Attendance a) => new { a.Date, a.CheckInAt, a.CheckOutAt, a.CheckInMethod, a.CheckOutMethod };

    /// <param name="At">The time just recorded, when it is not the check-in or check-out the record holds (the second check-in of a day keeps the first).</param>
    internal sealed record RecordedTime(Attendance Attendance, UserMessage Message, DateTimeOffset? At = null);
}
