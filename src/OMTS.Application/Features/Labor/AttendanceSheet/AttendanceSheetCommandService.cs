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
        if (record is not null && !HasStarted(target, record))
        {
            // The times of the day belong to another plan: this card has none to clear.
            record = null;
        }

        if (record is not null)
        {
            if (SharedWithAnotherPlan(target, record) is { } shared)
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
        // Only the periods worked: a plan of later in the day is not where the person is, and is the one to start when it is the plan they move to.
        var ordered = WorkPeriods.Started(record, target.Periods);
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
        var waiting = target.Periods.Except(ordered).ToList();
        var destinationPeriod = waiting.FirstOrDefault(p => p.WorkDayPlanId == plan.Id);
        if (destinationPeriod is null)
        {
            destinationPeriod = new WorkAssignment
            {
                EmployeeId = target.Employee.Id, Date = target.Day, RaftId = plan.RaftId, ZoneId = plan.ZoneId, JobTypeId = plan.JobTypeId!.Value, AssignedByAccountId = account, WorkDayPlanId = plan.Id,
            };
            assignments.Add(destinationPeriod);
        }

        (destinationPeriod.StartsAt, destinationPeriod.Method, destinationPeriod.CorrectionReason) = (at, AttendanceMethod.Correction, $"Chuyển sang kế hoạch {plan.Code}");
        WorkPeriods.PushBehind(at!.Value, waiting.Where(p => !ReferenceEquals(p, destinationPeriod)));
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

    /// <summary>Whether the times of the record are (also) those of this card: a card of the day, a day without job periods, or a plan the employee started.</summary>
    private static bool HasStarted(Target target, Attendance record) =>
        target.Plan is not { } plan || target.Periods.Count == 0 || record.CheckInAt is null || WorkPeriods.Started(record, target.Periods).Any(p => p.WorkDayPlanId == plan.Id);

    private static bool WorkedElsewhere(Target target, Attendance? record) =>
        target.Plan is { } plan && record is not null && WorkPeriods.Started(record, target.Periods).Any(p => p.WorkDayPlanId != plan.Id);

    /// <summary>The attendance record is one per day, so a card cannot lose it while the employee also worked on another plan.</summary>
    private static AppError? SharedWithAnotherPlan(Target target, Attendance record) =>
        target.Plan is { } plan && WorkedElsewhere(target, record)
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
        // The times the card shows: those of its own plan, not of another plan of the day.
        var elsewhere = WorkedElsewhere(target, record);
        (DateTimeOffset? CheckIn, DateTimeOffset? CheckOut) shown = elsewhere ? WorkPeriods.TimesOf(target.Plan!.Id, record, target.Periods) : (record?.CheckInAt, record?.CheckOutAt);
        // A new check-in time on the card of a plan that is not locked would start it live: the person in charge locks the plan first. A past day cannot be locked any more, so what was worked
        // then is entered as before and starts the plan.
        if (checkIn is not null && day >= timeProvider.Today() && !SameMinute(checkIn, shown.CheckIn) && target.Plan is { Status: WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready } notLocked)
        {
            return WorkDayPlanGateRules.NotLocked(notLocked);
        }

        (DateTimeOffset? Start, DateTimeOffset? End) expected = target.Plan is null ? (null, null) : AttendanceSheetBuilder.PlannedTimes(target.Plan);
        var inChanged = !SameMinute(checkIn, shown.CheckIn) && !SameMinute(checkIn, expected.Start);
        var outChanged = !SameMinute(checkOut, shown.CheckOut) && !SameMinute(checkOut, expected.End);
        if ((inChanged || outChanged) && note is null)
        {
            return AppError.Invalid("Reason");
        }

        // A time typed in after a scan of the same person for the same plan was refused needs a reason, so the person in charge says why the refusal does not stand.
        if (note is null && target.Plan is { } scanned
            && (checkIn is not null && !SameMinute(checkIn, shown.CheckIn) || checkOut is not null && !SameMinute(checkOut, shown.CheckOut))
            && (await scans.ListRefusedOfPlanAsync(target.Employee.Id, scanned.Id, cancellationToken)).Any(
                a => AttendanceScanReasons.IsSuspicious(a.ReasonCode) && (a.IsCheckIn ? checkIn is not null && !SameMinute(checkIn, shown.CheckIn) : checkOut is not null && !SameMinute(checkOut, shown.CheckOut))))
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

        if (elsewhere)
        {
            if (PutOnOwnSession(target, record, checkIn, checkOut, method, account, note) is { } overlaps)
            {
                return overlaps;
            }
        }
        else if (!SameMinute(record.CheckInAt, checkIn))
        {
            if (checkIn is { } startedAt && record.CheckInAt is null && target.Plan is { } first && WorkPeriods.Ordered(target.Periods).FirstOrDefault(p => p.WorkDayPlanId == first.Id) is { } own)
            {
                WorkPeriods.Start(own, startedAt, record, target.Periods);
            }
            else if (checkIn is { } movedTo && record.CheckInAt is not null)
            {
                // A changed check-in: the plans of the day still to come stay behind it.
                var started = WorkPeriods.Started(record, target.Periods);
                if (started.FirstOrDefault() is { StartsAt: not null } opening)
                {
                    opening.StartsAt = movedTo;
                }

                WorkPeriods.PushBehind(movedTo, target.Periods.Except(started));
            }

            (record.CheckInAt, record.CheckInMethod, record.CheckInRecordedByAccountId, record.CheckInReason) = (checkIn, checkIn is null ? null : method, account, note);
            // The card says which plan the time is for; a cleared time has no session.
            record.SessionPlanId = checkIn is null ? null : target.Plan?.Id;
        }

        if (!elsewhere && !SameMinute(record.CheckOutAt, checkOut))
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
            RecordId = target.Employee.Id, RecordCode = target.Employee.Code, ZoneId = target.Plan?.ZoneId, Before = before is null ? null : new { Date = day, CheckInAt = shown.CheckIn, CheckOutAt = shown.CheckOut },
            After = new { Date = day, PlanCode = target.Plan?.Code, CheckInAt = checkIn, CheckOutAt = checkOut, record.CheckInMethod, record.CheckOutMethod, Method = method }, Reason = note,
        });
        return null;
    }

    /// <summary>One session of the day while a card is edited: a period with its real start and end.</summary>
    private sealed record Session(WorkAssignment Period)
    {
        public DateTimeOffset? Start { get; set; }
        public DateTimeOffset? End { get; set; }
    }

    /// <summary>
    /// The times of one card on a day the employee also worked on another plan: they go to the sessions of this plan (a new one when the plan was not started), and the sessions of the other plans keep their times.
    /// Refused when the times cross another session of the day, or when an earlier session has no check-out. The record keeps the first check-in and the last check-out of the day. Nothing is saved.
    /// </summary>
    private AppError? PutOnOwnSession(Target target, Attendance record, DateTimeOffset? checkIn, DateTimeOffset? checkOut, AttendanceMethod method, Guid account, string? note)
    {
        var plan = target.Plan!;
        if (checkIn is not { } start)
        {
            return Refused($"Nhân viên còn làm kế hoạch khác trong ngày nên thẻ của {plan.Code} phải có giờ vào.", "SHARED_WITH_ANOTHER_PLAN");
        }

        var started = WorkPeriods.Started(record, target.Periods);
        var sessions = started.Select((p, i) => new Session(p)
        {
            Start = i == 0 ? record.CheckInAt : p.StartsAt,
            End = p.EndsAt ?? (i + 1 < started.Count ? started[i + 1].StartsAt : record.CheckOutAt),
        }).ToList();
        var own = sessions.Where(s => s.Period.WorkDayPlanId == plan.Id).ToList();
        if (own.Count == 0)
        {
            var period = target.Periods.Except(started).FirstOrDefault(p => p.WorkDayPlanId == plan.Id);
            if (period is null)
            {
                if (plan.JobTypeId is not { } jobType)
                {
                    return AppError.Invalid("Work day plan");
                }

                period = new WorkAssignment
                {
                    EmployeeId = target.Employee.Id, Date = target.Day, RaftId = plan.RaftId, ZoneId = plan.ZoneId, JobTypeId = jobType, AssignedByAccountId = account, WorkDayPlanId = plan.Id, StartsAt = start,
                };
                assignments.Add(period);
            }

            own.Add(new Session(period));
            sessions.Add(own[0]);
        }

        own[0].Start = start;
        own[^1].End = checkOut;
        sessions = sessions.OrderBy(s => s.Start).ToList();
        for (var i = 0; i < sessions.Count; i++)
        {
            var last = i == sessions.Count - 1;
            if (sessions[i].End <= sessions[i].Start || !last && (sessions[i].End is not { } end || end > sessions[i + 1].Start))
            {
                return Refused($"Giờ của {plan.Code} trùng với giờ làm kế hoạch khác trong ngày, hoặc kế hoạch làm trước đó chưa có giờ ra. Kiểm tra giờ vào, giờ ra của các thẻ trong ngày.", "OVERLAPS_ANOTHER_PLAN");
            }
        }

        var (dayStart, dayEnd) = (sessions[0].Start, sessions[^1].End);
        for (var i = 0; i < sessions.Count; i++)
        {
            var period = sessions[i].Period;
            // The first period of the day has no start time; one that was not the first gets its real start, which is the check-in of the record.
            if (i > 0 || period.StartsAt is not null)
            {
                period.StartsAt = sessions[i].Start;
            }

            period.EndsAt = i < sessions.Count - 1 ? sessions[i].End : null;
        }

        if (!SameMinute(record.CheckInAt, dayStart))
        {
            (record.CheckInAt, record.CheckInMethod, record.CheckInRecordedByAccountId, record.CheckInReason) = (dayStart, method, account, note);
        }

        if (!SameMinute(record.CheckOutAt, dayEnd))
        {
            (record.CheckOutAt, record.CheckOutMethod, record.CheckOutRecordedByAccountId, record.CheckOutReason) = (dayEnd, dayEnd is null ? null : method, account, note);
        }

        record.SessionPlanId = sessions[^1].Period.WorkDayPlanId;
        unitOfWork.MarkChanged(record);
        WorkPeriods.PushBehind(sessions[^1].Start!.Value, target.Periods.Where(p => sessions.All(s => !ReferenceEquals(s.Period, p))));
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
    /// The card becomes an absence (tracking only): the mark is added or changed. A day that has attendance loses it, unless the employee also worked on another plan, which that record belongs to too.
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
        if (record is not null && !HasStarted(target, record))
        {
            // Absent from this plan on a day worked on another one: that work stays.
            record = null;
        }

        if (record is not null)
        {
            if (SharedWithAnotherPlan(target, record) is { } shared)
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
