using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.Labor.Work;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor.AttendanceSheet;

/// <summary>
/// What the attendance sheet writes: it marks a card as worked (the check-in and check-out of the day, with a reason when the times are not the ones the plan expects), absent (excused or not, tracking only,
/// with the colleague who took the place) or clears it, for one card or for many at once, and moves the rest of a day to another work-day plan so the hours are shared between the plans by their
/// job periods. The Owner, or a Zone Manager with ATTENDANCE Edit in the zone of the card; never for a day in the future or in a locked pay period. Every change is an audit event of the employee
/// (<see cref="RecordType"/>) with the day in its values, which is what the history of a card reads.
/// </summary>
public sealed class AttendanceSheetCommandService(
    IWorkEmployeeReader employeeReader,
    IAttendanceRepository attendances,
    IAttendanceSheetRepository sheet,
    IWorkAssignmentRepository assignments,
    IWorkDayPlanRepository workPlans,
    IAttendanceSessionRepository scans,
    SheetAccess access,
    PayPeriodLock payPeriods,
    ICurrentUser currentUser,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    /// <summary>The record type of the audit events of the sheet; the record id is the employee.</summary>
    public const string RecordType = "AttendanceSheet";

    public const string MarkedAction = "AttendanceSheet.Marked";
    public const string AbsentAction = "AttendanceSheet.Absent";
    public const string ClearedAction = "AttendanceSheet.Cleared";
    public const string MovedAction = "AttendanceSheet.Moved";

    private const int MaxBulk = 100;

    private sealed record Target(Employee Employee, DateOnly Day, WorkDayPlan? Plan, IReadOnlyList<WorkAssignment> Periods);

    /// <summary>One card: worked (with the times) or absent.</summary>
    public async Task<Result<SheetCardSaved>> MarkAsync(MarkCardRequest request, CancellationToken cancellationToken)
    {
        if (request.Mark is not { } mark || !Enum.IsDefined(mark))
        {
            return AppError.Invalid("Status");
        }

        var prepared = await PrepareAsync(request.EmployeeId, request.Date, request.PlanId, cancellationToken);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        var target = prepared.Value!;
        var account = currentUser.AccountId ?? throw new InvalidOperationException("Attendance is marked by a logged-in user.");
        var refused = mark == SheetMark.Present
            ? await ApplyPresentAsync(target, request.CheckIn, request.CheckOut, request.Reason, account, cancellationToken)
            : await ApplyAbsentAsync(target, mark == SheetMark.ExcusedLeave ? AbsenceKind.Excused : AbsenceKind.Unexcused, request.Reason, request.SubstituteEmployeeId, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved("Attendance");
        return new SheetCardSaved(saved.Text, saved.Code);
    }

    /// <summary>The same check-in and check-out for every card; all of them are saved or none.</summary>
    public async Task<Result<SheetCardSaved>> MarkManyAsync(BulkMarkRequest request, CancellationToken cancellationToken)
    {
        var items = request.Items ?? [];
        if (items.Count is < 1 or > MaxBulk || items.Any(i => i.EmployeeId is null || i.Date is null))
        {
            return AppError.Invalid("Items");
        }

        var account = currentUser.AccountId ?? throw new InvalidOperationException("Attendance is marked by a logged-in user.");
        foreach (var item in items.DistinctBy(i => (i.EmployeeId, i.Date)))
        {
            var prepared = await PrepareAsync(item.EmployeeId, item.Date, item.PlanId, cancellationToken);
            var refused = prepared.IsSuccess ? await ApplyPresentAsync(prepared.Value!, request.CheckIn, request.CheckOut, request.Reason, account, cancellationToken) : prepared.Error;
            if (refused is not null)
            {
                unitOfWork.DiscardChanges();
                return refused;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved($"Attendance of {items.Count} cards");
        return new SheetCardSaved(saved.Text, saved.Code);
    }

    /// <summary>Hủy chấm công: the attendance of the day, or the absence mark of the card, goes.</summary>
    public async Task<Result<SheetCardSaved>> ClearAsync(ClearCardRequest request, CancellationToken cancellationToken)
    {
        var prepared = await PrepareAsync(request.EmployeeId, request.Date, request.PlanId, cancellationToken);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        var target = prepared.Value!;
        var removed = new List<string>();
        foreach (var mark in await sheet.ListAbsencesOfDayAsync(target.Employee.Id, target.Day, cancellationToken))
        {
            if (mark.WorkDayPlanId == target.Plan?.Id)
            {
                sheet.RemoveAbsence(mark);
                removed.Add(mark.Kind.ToString());
            }
        }

        var record = await attendances.GetAsync(target.Employee.Id, target.Day, cancellationToken);
        if (record is not null)
        {
            if (SharedWithAnotherPlan(target) is { } shared)
            {
                return shared;
            }

            sheet.RemoveAttendance(record);
        }

        if (record is null && removed.Count == 0)
        {
            var nothing = UserMessages.Saved("Attendance");
            return new SheetCardSaved(nothing.Text, nothing.Code);
        }

        audit.Record(new AuditEntry(ClearedAction, RecordType)
        {
            RecordId = target.Employee.Id, RecordCode = target.Employee.Code, ZoneId = target.Plan?.ZoneId,
            Before = new { Date = target.Day, PlanCode = target.Plan?.Code, record?.CheckInAt, record?.CheckOutAt, record?.CheckInMethod, record?.CheckOutMethod, Absence = removed.FirstOrDefault() },
            After = new { Date = target.Day, PlanCode = target.Plan?.Code },
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved("Attendance");
        return new SheetCardSaved(saved.Text, saved.Code);
    }

    /// <summary>
    /// Chuyển sang KNL khác: from <c>At</c> the employee works on another plan of the same day they are a confirmed member of. A job period of the new plan starts there, so the time before it
    /// stays with the plan the employee was on and the time after it goes to the new one, each with the job and the pay of its own plan.
    /// </summary>
    public async Task<Result<SheetCardSaved>> MoveAsync(MoveCardRequest request, CancellationToken cancellationToken)
    {
        if (request.ToPlanId is not { } toPlanId || toPlanId == Guid.Empty)
        {
            return AppError.Invalid("Work day plan");
        }

        var prepared = await PrepareAsync(request.EmployeeId, request.Date, null, cancellationToken);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        var target = prepared.Value!;
        var destination = await LoadPlanOfDayAsync(target.Employee, target.Day, toPlanId, cancellationToken);
        if (!destination.IsSuccess)
        {
            return destination.Error!;
        }

        var plan = destination.Value!;
        if (!await access.MayAsync(target.Employee, [plan.ZoneId], PermissionAction.Edit, cancellationToken))
        {
            return AppError.Forbidden;
        }

        // The person starts work on a plan that is not locked: only for a day already past, which cannot be locked any more.
        if (target.Day >= timeProvider.Today() && plan.Status is WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready)
        {
            return WorkDayPlanGateRules.NotLocked(plan);
        }

        var now = WorkRules.Now(timeProvider);
        var record = await attendances.GetAsync(target.Employee.Id, target.Day, cancellationToken);
        var typed = WorkRules.ParseTime(request.At);
        var at = typed is { } time ? WorkRules.At(target.Day, time) : target.Day == BusinessClock.ToBusinessDate(now) ? now : (DateTimeOffset?)null;
        var ordered = target.Periods.OrderBy(p => p.StartsAt is null ? 0 : 1).ThenBy(p => p.StartsAt).ToList();
        var check = new FieldCheck();
        check.Check(!string.IsNullOrWhiteSpace(request.At) ? typed is not null : at is not null, "Time");
        check.Check(plan.JobTypeId is not null, "Work day plan");
        check.Check(ordered.Count > 0 && record?.CheckInAt is not null, "Check-in");
        if (check.IsValid)
        {
            check.Check(at > record!.CheckInAt && at <= now && (record.CheckOutAt is not { } outAt || at < outAt) && (ordered[^1].StartsAt is not { } last || at > last), "Time");
        }

        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        if (ordered[^1].WorkDayPlanId == plan.Id)
        {
            return Refused($"Nhân viên đang làm kế hoạch {plan.Code}.", "ALREADY_ON_PLAN");
        }

        var account = currentUser.AccountId ?? throw new InvalidOperationException("Attendance is marked by a logged-in user.");
        var from = ordered[^1];
        assignments.Add(new WorkAssignment
        {
            EmployeeId = target.Employee.Id, Date = target.Day, RaftId = plan.RaftId, ZoneId = plan.ZoneId, JobTypeId = plan.JobTypeId!.Value, StartsAt = at,
            AssignedByAccountId = account, Method = AttendanceMethod.Correction, CorrectionReason = $"Chuyển sang kế hoạch {plan.Code}", WorkDayPlanId = plan.Id,
        });
        // The person is now working on the other plan: its code is the one to check out of.
        record!.SessionPlanId = plan.Id;
        unitOfWork.MarkChanged(record);
        audit.Record(new AuditEntry(MovedAction, RecordType)
        {
            RecordId = target.Employee.Id, RecordCode = target.Employee.Code, ZoneId = plan.ZoneId,
            Before = new { Date = target.Day, PlanCode = from.WorkDayPlan?.Code },
            After = new { Date = target.Day, PlanCode = plan.Code, At = at },
            Reason = $"Chuyển sang kế hoạch {plan.Code}",
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved("Attendance");
        return new SheetCardSaved(saved.Text, saved.Code);
    }

    // ---- shared steps ----

    /// <summary>The employee, the plan (when given: of that day, not cancelled, the employee confirmed on it), the job periods of the day, the right to change them and the pay period.</summary>
    private async Task<Result<Target>> PrepareAsync(Guid? employeeId, DateOnly? date, Guid? planId, CancellationToken cancellationToken)
    {
        var check = new FieldCheck();
        check.Check(employeeId is { } e && e != Guid.Empty, "Employee");
        check.Check(date is { } d && d != default && d <= timeProvider.Today(), "Date");
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        var day = date!.Value;
        var employee = (await employeeReader.GetForWorkAsync([employeeId!.Value], cancellationToken)).FirstOrDefault();
        if (employee is null)
        {
            return AppError.NotFound;
        }

        WorkDayPlan? plan = null;
        if (planId is { } id)
        {
            var loaded = await LoadPlanOfDayAsync(employee, day, id, cancellationToken);
            if (!loaded.IsSuccess)
            {
                return loaded.Error!;
            }

            plan = loaded.Value;
        }

        var periods = await assignments.ListOfEmployeesAsync([employee.Id], day, cancellationToken);
        if (!await access.MayAsync(employee, plan is not null ? [plan.ZoneId] : periods.Select(p => p.ZoneId), PermissionAction.Edit, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (await payPeriods.CheckAsync(day, cancellationToken) is { } locked)
        {
            return locked;
        }

        return new Target(employee, day, plan, periods);
    }

    private async Task<Result<WorkDayPlan>> LoadPlanOfDayAsync(Employee employee, DateOnly day, Guid planId, CancellationToken cancellationToken)
    {
        var plan = await sheet.GetPlanAsync(planId, cancellationToken);
        if (plan is null || plan.WorkDate != day || plan.Status == WorkDayPlanStatus.Cancelled)
        {
            return AppError.Invalid("Work day plan");
        }

        var members = await sheet.ListPlanMembersAsync(planId, cancellationToken);
        return members.Any(m => m.EmployeeId == employee.Id && m.IsConfirmed) ? plan : AppError.Invalid("Plan member");
    }

    /// <summary>The attendance record is one per day, so a card cannot lose it while the employee has job periods on another plan.</summary>
    private static AppError? SharedWithAnotherPlan(Target target) =>
        target.Plan is { } plan && target.Periods.Any(p => p.WorkDayPlanId != plan.Id)
            ? Refused($"Nhân viên còn làm kế hoạch khác trong ngày nên chưa thể bỏ chấm công của {plan.Code}.", "SHARED_WITH_ANOTHER_PLAN")
            : null;

    private static AppError Refused(string text, string reasonCode) => AppError.Conflict(UserMessages.WorkPlanRefused(text), new Dictionary<string, object?> { ["reasonCode"] = reasonCode });

    private static bool SameMinute(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null || b is null ? a is null && b is null : a.Value.ToUniversalTime().Ticks / TimeSpan.TicksPerMinute == b.Value.ToUniversalTime().Ticks / TimeSpan.TicksPerMinute;

    /// <summary>
    /// The day becomes worked: the times are those asked for (a check-out at or before the check-in is the next day), neither in the future. A time that differs from the one recorded and from the one the plan
    /// expects needs a reason; the method is then Correction, otherwise Manual. A mark of absence on the card goes. Nothing is saved.
    /// </summary>
    private async Task<AppError?> ApplyPresentAsync(Target target, string? checkInText, string? checkOutText, string? reason, Guid account, CancellationToken cancellationToken)
    {
        var check = new FieldCheck();
        var inTime = WorkRules.ParseTime(checkInText);
        var outTime = WorkRules.ParseTime(checkOutText);
        check.Check(string.IsNullOrWhiteSpace(checkInText) || inTime is not null, "Check-in");
        check.Check(string.IsNullOrWhiteSpace(checkOutText) || outTime is not null, "Check-out");
        check.Check(inTime is not null || outTime is not null, "Check-in");
        var note = check.Optional(reason, "Reason", WorkRules.MaxReason);
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        var day = target.Day;
        var now = WorkRules.Now(timeProvider);
        DateTimeOffset? checkIn = inTime is { } i ? WorkRules.At(day, i) : null;
        DateTimeOffset? checkOut = outTime is { } o ? WorkRules.At(day, o) : null;
        if (checkOut is { } end && checkIn is { } start && end <= start)
        {
            checkOut = end.AddDays(1);
        }

        check.Check(checkIn is null || checkIn <= now, "Check-in");
        check.Check(checkOut is null || checkOut <= now, "Check-out");
        check.Check(checkIn is null || checkOut is null || checkOut - checkIn <= WorkRules.MaxShift, "Check-out");
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        var record = await attendances.GetAsync(target.Employee.Id, day, cancellationToken);
        // A new check-in time on the card of a plan that is not locked would start it live: the person in charge locks the plan first. A past day cannot be locked any more, so what was worked
        // then is entered as before and starts the plan.
        if (checkIn is not null && day >= timeProvider.Today() && !SameMinute(checkIn, record?.CheckInAt) && target.Plan is { Status: WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready } notLocked)
        {
            return WorkDayPlanGateRules.NotLocked(notLocked);
        }

        (DateTimeOffset? Start, DateTimeOffset? End) expected = target.Plan is null ? (null, null) : AttendanceSheetBuilder.PlannedTimes(target.Plan);
        var inChanged = !SameMinute(checkIn, record?.CheckInAt) && !SameMinute(checkIn, expected.Start);
        var outChanged = !SameMinute(checkOut, record?.CheckOutAt) && !SameMinute(checkOut, expected.End);
        if ((inChanged || outChanged) && note is null)
        {
            return AppError.Invalid("Reason");
        }

        // A time typed in after a scan of the same person for the same plan was refused needs a reason, so the person in charge says why the refusal does not stand.
        if (note is null && target.Plan is { } scanned
            && (checkIn is not null && !SameMinute(checkIn, record?.CheckInAt) || checkOut is not null && !SameMinute(checkOut, record?.CheckOutAt))
            && (await scans.ListRefusedOfPlanAsync(target.Employee.Id, scanned.Id, cancellationToken)).Any(
                a => AttendanceScanReasons.IsSuspicious(a.ReasonCode) && (a.IsCheckIn ? checkIn is not null && !SameMinute(checkIn, record?.CheckInAt) : checkOut is not null && !SameMinute(checkOut, record?.CheckOutAt))))
        {
            return AppError.Invalid("Reason");
        }

        var method = note is null ? AttendanceMethod.Manual : AttendanceMethod.Correction;
        var before = record is null ? null : new { record.CheckInAt, record.CheckOutAt, record.CheckInMethod, record.CheckOutMethod };
        if (record is null)
        {
            record = new Attendance { EmployeeId = target.Employee.Id, Date = day };
            attendances.Add(record);
        }

        if (!SameMinute(record.CheckInAt, checkIn))
        {
            (record.CheckInAt, record.CheckInMethod, record.CheckInRecordedByAccountId, record.CheckInReason) = (checkIn, checkIn is null ? null : method, account, note);
            // The card says which plan the time is for; a cleared time has no session.
            record.SessionPlanId = checkIn is null ? null : target.Plan?.Id;
        }

        if (!SameMinute(record.CheckOutAt, checkOut))
        {
            (record.CheckOutAt, record.CheckOutMethod, record.CheckOutRecordedByAccountId, record.CheckOutReason) = (checkOut, checkOut is null ? null : method, account, note);
        }

        if (record.CheckInAt is { } finalIn && record.CheckOutAt is { } finalOut && finalOut <= finalIn)
        {
            return AppError.Invalid("Check-out");
        }

        foreach (var mark in await sheet.ListAbsencesOfDayAsync(target.Employee.Id, day, cancellationToken))
        {
            if (mark.WorkDayPlanId is null || mark.WorkDayPlanId == target.Plan?.Id)
            {
                sheet.RemoveAbsence(mark);
            }
        }

        if (target.Plan is { } plan && checkIn is not null)
        {
            await StartPlanAsync(plan.Id, cancellationToken);
        }

        audit.Record(new AuditEntry(MarkedAction, RecordType)
        {
            RecordId = target.Employee.Id, RecordCode = target.Employee.Code, ZoneId = target.Plan?.ZoneId, Before = before is null ? null : new { Date = day, before.CheckInAt, before.CheckOutAt },
            After = new { Date = day, PlanCode = target.Plan?.Code, record.CheckInAt, record.CheckOutAt, record.CheckInMethod, record.CheckOutMethod, Method = method }, Reason = note,
        });
        return null;
    }

    /// <summary>The first check-in of a person on a plan starts it (In progress): a locked plan, or, for a day already past that was never locked, a plan still Staffing or Ready.</summary>
    private async Task StartPlanAsync(Guid planId, CancellationToken cancellationToken)
    {
        if (await workPlans.GetForEditAsync(planId, cancellationToken) is not { Status: WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready or WorkDayPlanStatus.Locked } plan)
        {
            return;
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

    /// <summary>
    /// The card becomes an absence (tracking only): the mark is added or changed. A day that has attendance loses it, unless the employee also has job periods on another plan, which that record belongs to too.
    /// The one who took the place must be on the plan. Nothing is saved.
    /// </summary>
    private async Task<AppError?> ApplyAbsentAsync(Target target, AbsenceKind kind, string? reason, Guid? substituteId, CancellationToken cancellationToken)
    {
        var check = new FieldCheck();
        var note = check.Optional(reason, "Reason", WorkRules.MaxReason);
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        if (substituteId is { } substitute)
        {
            var onPlan = target.Plan is not null && (await sheet.ListPlanMembersAsync(target.Plan.Id, cancellationToken)).Any(m => m.EmployeeId == substitute);
            if (!onPlan || substitute == target.Employee.Id)
            {
                return AppError.Invalid("Substitute");
            }
        }

        var record = await attendances.GetAsync(target.Employee.Id, target.Day, cancellationToken);
        if (record is not null)
        {
            if (SharedWithAnotherPlan(target) is { } shared)
            {
                return shared;
            }

            sheet.RemoveAttendance(record);
        }

        var mark = await sheet.GetAbsenceAsync(target.Employee.Id, target.Day, target.Plan?.Id, cancellationToken);
        var before = mark is null ? null : new { Date = target.Day, PlanCode = target.Plan?.Code, mark.Kind };
        if (mark is null)
        {
            mark = new AttendanceAbsence { EmployeeId = target.Employee.Id, Date = target.Day, WorkDayPlanId = target.Plan?.Id };
            sheet.AddAbsence(mark);
        }

        (mark.Kind, mark.Reason, mark.SubstituteEmployeeId) = (kind, note, substituteId);
        audit.Record(new AuditEntry(AbsentAction, RecordType)
        {
            RecordId = target.Employee.Id, RecordCode = target.Employee.Code, ZoneId = target.Plan?.ZoneId, Before = before is not null ? before : record is null ? null : new { Date = target.Day, record.CheckInAt, record.CheckOutAt },
            After = new { Date = target.Day, PlanCode = target.Plan?.Code, Kind = kind, SubstituteEmployeeId = substituteId }, Reason = note,
        });
        return null;
    }
}
