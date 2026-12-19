using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Domain.Common;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Workforce;

/// <summary>An employee of a record on the day of the record: the day the work assignment and the attendance are looked at.</summary>
public sealed record CrewDay(Guid EmployeeId, DateOnly Day);

/// <summary>The record a completion is about, for the audit row of an override.</summary>
public sealed record RecordRef(string Type, Guid Id, string? Code, Guid? ZoneId);

/// <summary>The Cooperative Owner's answer to MSG-LABOR-37: complete anyway (<c>ownerApproved</c>), with a reason of 1 to 1000 characters (<c>approvalReason</c>).</summary>
public sealed record CompletionApproval(bool OwnerApproved, string? Reason);

/// <summary>An employee still to be checked out, as the 409 of MSG-LABOR-37 lists them.</summary>
public sealed record OpenAttendanceEmployee(Guid Id, string? Code, string Name, bool CheckedIn);

public static class CrewAttendanceStatus
{
    /// <summary>No work assignment that day (a back-dated record, or one skipped when the record was saved) and no attendance.</summary>
    public const string NotAssigned = "NotAssigned";
    public const string NotCheckedIn = "NotCheckedIn";
    public const string Working = "Working";
    public const string Done = "Done";
}

/// <summary>
/// What the crew of a nursery, seeding or harvest record did on the day of the record (decision of 17/11/2026), and the one rule that depends on it: the record cannot be completed while an employee who has
/// a work assignment (zone or raft) that day is not checked out. An employee with no assignment that day never blocks. Written once for the three completions.
/// </summary>
public sealed class RecordCrewAttendance(
    IWorkAssignmentRepository assignments,
    IAttendanceRepository attendances,
    IAttendanceSettingsRepository settings,
    IWorkEmployeeReader employeeReader,
    ZoneAccessGuard zones,
    AuditLogService audit,
    PayPeriodLock payPeriods,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string ReasonCode = "ATTENDANCE_OPEN";
    public const string OverrideAudit = "Record.CompletedWithOpenAttendance";
    public const string AutoCheckOutAudit = "Attendance.CheckedOutOnCompletion";

    /// <param name="Session">The plan the shift of the day is on, with its status; null when it is on no plan.</param>
    private sealed record State(bool Assigned, Attendance? Record, int? PaidMinutes, WorkDayPlan? Session);

    /// <summary>The crew of one record as its view shows it: the work time and the attendance status of each member on the day of the record.</summary>
    public async Task<IReadOnlyList<CrewMemberView>> ViewAsync(IEnumerable<IRecordEmployee> crew, DateOnly day, CancellationToken cancellationToken)
    {
        var members = crew.ToList();
        var states = await ReadAsync(members.Select(m => new CrewDay(m.EmployeeId, day)), cancellationToken);
        return Build(members, day, states);
    }

    /// <summary>The same for many records at once (the lots of a list): one read per day instead of one per record.</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<CrewMemberView>>> ViewsAsync(
        IEnumerable<(Guid RecordId, IEnumerable<IRecordEmployee> Crew, DateOnly Day)> records, CancellationToken cancellationToken)
    {
        var list = records.Select(r => (r.RecordId, Crew: r.Crew.ToList(), r.Day)).ToList();
        var states = await ReadAsync(list.SelectMany(r => r.Crew.Select(m => new CrewDay(m.EmployeeId, r.Day))), cancellationToken);
        return list.ToDictionary(r => r.RecordId, r => Build(r.Crew, r.Day, states));
    }

    /// <summary>
    /// Null when the record may be completed. Completing ends the shift (owner decision of 03/12/2026): an employee still checked in, on a shift no older than the longest one, is checked out now, on the same
    /// save as the completion. Whoever is left (never checked in, a forgotten older shift, a locked pay period) refuses it with 409 MSG-LABOR-37, <c>reasonCode</c> <c>ATTENDANCE_OPEN</c>, <c>employees</c> and
    /// <c>confirmFlag</c> <c>ownerApproved</c>; the Cooperative Owner, and only the Owner, completes anyway with <paramref name="approval"/> and a reason, which the audit log keeps. A refusal checks nobody out.
    /// A person at work on another plan of the day that is not over has left this record: that shift goes on there, so it neither ends nor refuses the completion.
    /// </summary>
    /// <param name="plan">The work-day plan this completion ends, when it has one.</param>
    public async Task<AppError?> CheckCompletionAsync(IEnumerable<CrewDay> crew, CompletionApproval? approval, RecordRef record, CancellationToken cancellationToken, WorkDayPlan? plan = null)
    {
        var days = crew.Distinct().ToList();
        if (days.Count == 0)
        {
            return null;
        }

        var states = await ReadAsync(days, cancellationToken);
        var open = days.Where(d => states[d] is { Assigned: true } s && s.Record?.CheckOutAt is null && !WorksElsewhere(s, plan)).ToList();
        var now = WorkRules.Now(timeProvider);
        var ending = new List<CrewDay>();
        foreach (var d in open)
        {
            if (states[d].Record is { CheckInAt: { } checkIn } && now > checkIn && now - checkIn <= WorkRules.MaxShift && await payPeriods.CheckAsync(d.Day, cancellationToken) is null)
            {
                ending.Add(d);
            }
        }

        open = open.Except(ending).ToList();
        if (open.Count == 0)
        {
            await CheckOutAsync(ending, now, record, cancellationToken);
            return null;
        }

        var people = (await employeeReader.GetForWorkAsync(open.Select(d => d.EmployeeId).Distinct().ToList(), cancellationToken)).ToDictionary(e => e.Id);
        var employees = open.Select(d => d.EmployeeId).Distinct()
            .Where(people.ContainsKey)
            .Select(id => new OpenAttendanceEmployee(id, people[id].Code, people[id].FullName, open.Any(d => d.EmployeeId == id && states[d].Record?.CheckInAt is not null)))
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        if (approval is not { OwnerApproved: true })
        {
            return AppError.Conflict(
                WorkMessages.AttendanceOpen(employees.Select(e => e.Name).ToList()),
                new Dictionary<string, object?> { ["reasonCode"] = ReasonCode, ["confirmFlag"] = "ownerApproved", ["employees"] = employees });
        }

        if (!await zones.IsCooperativeOwnerAsync(cancellationToken))
        {
            return AppError.Forbidden;
        }

        var check = new FieldCheck();
        var reason = check.Required(approval.Reason, "ApprovalReason", WorkRules.MaxReason);
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        audit.Record(new AuditEntry(OverrideAudit, record.Type)
        {
            RecordId = record.Id, RecordCode = record.Code, ZoneId = record.ZoneId, Reason = reason,
            After = new { NotCheckedOut = employees.Select(e => e.Code is { Length: > 0 } code ? $"{code} {e.Name}" : e.Name).ToList() },
        });
        await CheckOutAsync(ending, now, record, cancellationToken);
        return null;
    }

    /// <summary>
    /// Completing a work-day plan ends the shift on it on the same save, whatever ends it (a harvest lot, lanes left out, a nursery batch, a seeding session, "Hoàn thành", or a cancellation): each person of
    /// <paramref name="crew"/> (everybody assigned to the plan when none is named) still checked in on <paramref name="plan"/>, on a shift no older than the longest one and outside a locked pay period, is checked out now. Nobody is refused and nothing else
    /// changes: a person who never checked in stays without a time, and a person whose open shift is on another plan of the day stays checked in there.
    /// </summary>
    public async Task EndPlanShiftsAsync(WorkDayPlan plan, IEnumerable<Employee>? crew, RecordRef record, CancellationToken cancellationToken)
    {
        var ids = (crew?.Select(e => e.Id) ?? (await assignments.ListOfPlansAsync([plan.Id], cancellationToken)).Select(a => a.EmployeeId)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var day = plan.WorkDate;
        var now = WorkRules.Now(timeProvider);
        var periods = (await assignments.ListOfEmployeesAsync(ids, day, cancellationToken)).ToLookup(a => a.EmployeeId);
        var records = (await attendances.ListOfEmployeesAsync(ids, day, cancellationToken)).ToDictionary(a => a.EmployeeId);
        var ending = new List<CrewDay>();
        foreach (var id in ids)
        {
            if (records.GetValueOrDefault(id) is not { CheckInAt: not null, CheckOutAt: null } attendance || !MayEnd(attendance, periods[id], now))
            {
                continue;
            }

            if (WorkPeriods.SessionPlanOf(attendance, periods[id]) == plan.Id)
            {
                ending.Add(new CrewDay(id, day));
            }
        }

        if (ending.Count > 0 && await payPeriods.CheckAsync(day, cancellationToken) is null)
        {
            await CheckOutAsync(ending, now, record, cancellationToken);
        }
    }

    /// <summary>Whether the open shift is young enough to end now: the longest shift is counted from the start of the session, not from an earlier plan of the day.</summary>
    private static bool MayEnd(Attendance attendance, IEnumerable<WorkAssignment> periods, DateTimeOffset now)
    {
        var started = WorkPeriods.Started(attendance, periods);
        var start = started.Count > 1 && started[^1].StartsAt is { } session ? session : attendance.CheckInAt!.Value;
        return now > start && now - start <= WorkRules.MaxShift;
    }

    private static bool WorksElsewhere(State state, WorkDayPlan? completing) =>
        state is { Record.CheckInAt: not null, Session: { } session } && session.Id != completing?.Id
        && session.Status is not (WorkDayPlanStatus.Completed or WorkDayPlanStatus.Cancelled);

    /// <summary>Puts the check-out of the people whose shift ends with this completion on the unit of work; the completion saves it.</summary>
    private async Task CheckOutAsync(IReadOnlyList<CrewDay> ending, DateTimeOffset now, RecordRef record, CancellationToken cancellationToken)
    {
        foreach (var d in ending)
        {
            if (await attendances.GetAsync(d.EmployeeId, d.Day, cancellationToken) is not { CheckInAt: not null, CheckOutAt: null } attendance)
            {
                continue;
            }

            var reason = $"Tự ghi ra về khi hoàn tất {record.Code ?? record.Type}";
            (attendance.CheckOutAt, attendance.CheckOutMethod, attendance.CheckOutRecordedByAccountId, attendance.CheckOutReason) = (now, AttendanceMethod.Manual, currentUser.AccountId, reason);
            unitOfWork.MarkChanged(attendance);
            audit.Record(new AuditEntry(AutoCheckOutAudit, nameof(Attendance))
            {
                RecordId = attendance.Id, RecordCode = record.Code, ZoneId = record.ZoneId, Reason = reason, After = new { attendance.EmployeeId, attendance.Date, CheckOutAt = now },
            });
        }
    }

    private async Task<Dictionary<CrewDay, State>> ReadAsync(IEnumerable<CrewDay> days, CancellationToken cancellationToken)
    {
        var all = days.Distinct().ToList();
        var states = new Dictionary<CrewDay, State>();
        var versions = await settings.ListAsync(cancellationToken);
        foreach (var group in all.GroupBy(d => d.Day))
        {
            var ids = group.Select(d => d.EmployeeId).Distinct().ToList();
            var periods = (await assignments.ListOfEmployeesAsync(ids, group.Key, cancellationToken)).ToLookup(a => a.EmployeeId);
            var records = (await attendances.ListOfEmployeesAsync(ids, group.Key, cancellationToken)).ToDictionary(a => a.EmployeeId);
            var inForce = AttendanceSettingsVersion.EffectiveOn(versions, group.Key);
            foreach (var d in group)
            {
                var record = records.GetValueOrDefault(d.EmployeeId);
                // The same paid time as the attendance board and payroll (L14): break taken off, rounded down. With no job period (no assignment) there is nothing to price, so the raw time stays.
                int? paid = record is { CheckInAt: not null, CheckOutAt: not null } && periods.Contains(d.EmployeeId)
                    ? WorkHoursCalculator.Calculate(record, periods[d.EmployeeId], inForce).Jobs.Sum(j => j.Minutes)
                    : null;
                var sessionId = record is null ? null : WorkPeriods.SessionPlanOf(record, periods[d.EmployeeId]);
                var session = sessionId is null ? null : periods[d.EmployeeId].FirstOrDefault(p => p.WorkDayPlanId == sessionId)?.WorkDayPlan;
                states[d] = new State(periods.Contains(d.EmployeeId), record, paid, session);
            }
        }

        return states;
    }

    /// <summary>
    /// <c>work.minutes</c> is the paid time of the day: check-in to check-out with the break taken off and rounded down, as the attendance board and payroll count it (one number, L14); with no work assignment it is
    /// the raw time from check-in to check-out. Null until the check-out.
    /// </summary>
    private static IReadOnlyList<CrewMemberView> Build(IReadOnlyList<IRecordEmployee> members, DateOnly day, IReadOnlyDictionary<CrewDay, State> states) =>
        RecordCrewService.ViewOf(members).Select(view =>
        {
            var state = states[new CrewDay(view.Id, day)];
            var record = state.Record;
            var work = record is null ? null : new CrewWorkView(
                record.CheckInAt, record.CheckOutAt,
                state.PaidMinutes ?? (record.CheckInAt is { } i && record.CheckOutAt is { } o && o > i ? (int)Math.Floor((o - i).TotalMinutes) : null));
            var status = record?.CheckOutAt is not null ? CrewAttendanceStatus.Done
                : record?.CheckInAt is not null ? CrewAttendanceStatus.Working
                : state.Assigned ? CrewAttendanceStatus.NotCheckedIn
                : CrewAttendanceStatus.NotAssigned;
            return view with { Work = work, Attendance = status };
        }).ToList();
}
