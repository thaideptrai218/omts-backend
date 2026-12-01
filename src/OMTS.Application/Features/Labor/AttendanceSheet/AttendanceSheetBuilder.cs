using OMTS.Application.Common;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor.AttendanceSheet;

/// <summary>What the sheet is built from: everything for the employees and days it shows, already read.</summary>
internal sealed record SheetData(
    IReadOnlyList<Employee> Employees,
    IReadOnlyList<Attendance> Attendances,
    IReadOnlyList<WorkAssignment> Assignments,
    IReadOnlyList<WorkDayPlanMember> Members,
    IReadOnlyList<AttendanceAbsence> Absences,
    IReadOnlyList<EmployeeRequest> Leaves,
    IReadOnlyList<AttendanceSettingsVersion> Settings,
    AttendanceEvidenceIndex? Evidence = null);

/// <summary>
/// The attendance sheet: for each employee and day the cards (one per work-day plan the employee is a confirmed member of, or one for the day when there is attendance or leave with no plan), each with its
/// status, times and share of the công. The hours of the day are those payroll uses (<see cref="WorkHoursCalculator"/>, break and rounding of the settings in force that day) and the công of a job is the
/// hours to công table of the same settings (<see cref="AttendanceSettingsVersion.ShiftsOf"/>), shared between the plans of the day by their minutes, so the total of a period is the one payroll counts for a
/// per-shift employee. A day that is not complete counts nothing. Pure: nothing is read or written here.
/// </summary>
internal static class AttendanceSheetBuilder
{
    public static IReadOnlyList<SheetEmployee> Build(SheetData data, DateOnly from, DateOnly to, DateTimeOffset now)
    {
        var today = BusinessClock.ToBusinessDate(now);
        var attendances = data.Attendances.ToDictionary(a => (a.EmployeeId, a.Date));
        var assignments = data.Assignments.ToLookup(a => (a.EmployeeId, a.Date));
        var members = data.Members.Where(m => m.IsConfirmed && m.Plan.Status != WorkDayPlanStatus.Cancelled).ToLookup(m => (m.EmployeeId, m.Plan.WorkDate));
        var absences = data.Absences.ToLookup(a => (a.EmployeeId, a.Date));
        var leaves = data.Leaves.ToLookup(l => l.EmployeeId);
        var result = new List<SheetEmployee>(data.Employees.Count);
        foreach (var employee in data.Employees)
        {
            var days = new List<SheetDay>();
            for (var day = from; day <= to; day = day.AddDays(1))
            {
                attendances.TryGetValue((employee.Id, day), out var record);
                var onLeave = leaves[employee.Id].Any(l => l.FromDate <= day && l.ToDate >= day);
                var cards = CardsOf(
                    employee, day, record, assignments[(employee.Id, day)].OrderBy(p => p.StartsAt is null ? 0 : 1).ThenBy(p => p.StartsAt).ToList(),
                    members[(employee.Id, day)].Select(m => m.Plan).DistinctBy(p => p.Id).ToList(), absences[(employee.Id, day)].ToList(), onLeave,
                    AttendanceSettingsVersion.EffectiveOn(data.Settings, day), today, now, data.Evidence ?? AttendanceEvidenceIndex.Empty, out var cong, out var minutes);
                if (cards.Count > 0)
                {
                    days.Add(new SheetDay(day, cards, cong, minutes, DayStatus(cards)));
                }
            }

            result.Add(new SheetEmployee(
                employee.Id, employee.Code, employee.FullName, WorkRules.TypeOn(employee, to), employee.PhoneNumber, employee.PhotoUrl, days, days.Sum(d => d.Cong), days.Sum(d => d.Minutes)));
        }

        return result;
    }

    private static List<SheetCard> CardsOf(
        Employee employee, DateOnly day, Attendance? record, IReadOnlyList<WorkAssignment> periods, IReadOnlyList<WorkDayPlan> plans, IReadOnlyList<AttendanceAbsence> absences,
        bool onLeave, AttendanceSettingsVersion? settings, DateOnly today, DateTimeOffset now, AttendanceEvidenceIndex evidence, out decimal dayCong, out int dayMinutes)
    {
        var hours = WorkHoursCalculator.Calculate(record?.CheckInAt, record?.CheckOutAt, periods, settings);
        var shares = Shares(hours, settings);
        dayCong = hours.Jobs.Sum(j => AttendanceSettingsVersion.ShiftsOf(settings, j.Minutes));
        dayMinutes = hours.Jobs.Sum(j => j.Minutes);
        var cards = new List<SheetCard>();
        var wholeDay = absences.FirstOrDefault(a => a.WorkDayPlanId is null);
        foreach (var plan in plans.OrderBy(p => p.StartsAt).ThenBy(p => p.Code, StringComparer.Ordinal))
        {
            var (checkIn, checkOut) = TimesOf(plan.Id, record, periods);
            var (plannedStart, plannedEnd) = PlannedTimes(plan);
            var absence = absences.FirstOrDefault(a => a.WorkDayPlanId == plan.Id) ?? wholeDay;
            var status = StatusOf(absence, onLeave, checkIn, checkOut, day, plannedStart, today, now);
            var mine = shares.Where(s => s.PlanId == plan.Id).ToList();
            var inEvidence = AttendanceEvidenceIndex.Backed(checkIn is null ? null : evidence.EvidenceOf(employee.Id, plan.Id, day, isCheckIn: true), checkIn, record?.CheckInAt, record?.CheckInMethod);
            var outEvidence = AttendanceEvidenceIndex.Backed(checkOut is null ? null : evidence.EvidenceOf(employee.Id, plan.Id, day, isCheckIn: false), checkOut, record?.CheckOutAt, record?.CheckOutMethod);
            var refused = evidence.RefusedOf(employee.Id, plan.Id, day);
            cards.Add(new SheetCard(
                $"{employee.Id:N}:{day:yyyyMMdd}:{plan.Id:N}", employee.Id, day, plan.Id, plan.Code, plan.Kind, plan.JobType?.Name ?? string.Empty, plan.Raft?.Code, plan.ZoneId,
                plan.WorkShift?.Name, plan.Note, plannedStart, plannedEnd, checkIn, checkOut, status, mine.Sum(s => s.Cong), mine.Sum(s => s.Minutes))
            {
                AbsenceReason = absence?.Reason,
                SubstituteEmployeeId = absence?.SubstituteEmployeeId,
                SubstituteName = absence?.Substitute?.FullName,
                FromRequest = absence is null && IsLeave(status),
                CheckInMethod = MethodOf(checkIn, record?.CheckInAt, record?.CheckInMethod, inEvidence),
                CheckOutMethod = MethodOf(checkOut, record?.CheckOutAt, record?.CheckOutMethod, outEvidence),
                CheckInEvidence = inEvidence,
                CheckOutEvidence = outEvidence,
                Suspicious = refused.Count > 0,
                RefusedScans = refused,
            });
        }

        if (cards.Count > 0)
        {
            return cards;
        }

        // No plan on the day: the day itself has a card when there is something to show for it.
        var first = periods.FirstOrDefault();
        var any = record is { CheckInAt: not null } or { CheckOutAt: not null };
        if (!any && wholeDay is null && !onLeave && first is null)
        {
            return cards;
        }

        var (inAt, outAt) = (record?.CheckInAt, record?.CheckOutAt);
        var dayStatus = StatusOf(wholeDay, onLeave, inAt, outAt, day, null, today, now);
        cards.Add(new SheetCard(
            $"{employee.Id:N}:{day:yyyyMMdd}:day", employee.Id, day, null, null, null, first?.JobType?.Name ?? string.Empty, first?.Raft?.Code, first?.ZoneId, null, null, null, null,
            inAt, outAt, dayStatus, dayCong, dayMinutes)
        {
            AbsenceReason = wholeDay?.Reason,
            SubstituteEmployeeId = wholeDay?.SubstituteEmployeeId,
            SubstituteName = wholeDay?.Substitute?.FullName,
            FromRequest = wholeDay is null && IsLeave(dayStatus),
            CheckInMethod = MethodOf(inAt, record?.CheckInAt, record?.CheckInMethod, null),
            CheckOutMethod = MethodOf(outAt, record?.CheckOutAt, record?.CheckOutMethod, null),
        });
        return cards;
    }

    /// <summary>
    /// How the time a card shows was recorded: a scan that backs it is QR, an approved request that answers a refused scan is Request; otherwise the method of the attendance record when the card shows its time, and
    /// Manual for a time that comes from a job period the sheet moved the person to.
    /// </summary>
    private static string? MethodOf(DateTimeOffset? shown, DateTimeOffset? recorded, AttendanceMethod? method, AttendanceEvidence? evidence)
    {
        if (shown is null)
        {
            return null;
        }

        if (evidence is not null)
        {
            return evidence.Accepted ? "QR" : AttendanceEvidenceIndex.MethodName(AttendanceMethod.Request);
        }

        return recorded == shown ? AttendanceEvidenceIndex.MethodName(method) : AttendanceEvidenceIndex.MethodName(AttendanceMethod.Manual);
    }

    private static bool IsLeave(SheetStatus status) => status is SheetStatus.ExcusedLeave or SheetStatus.UnexcusedLeave;

    /// <summary>The planned start and end of a plan: its own times, else those of its work shift.</summary>
    internal static (DateTimeOffset? Start, DateTimeOffset? End) PlannedTimes(WorkDayPlan plan)
    {
        DateTimeOffset? start = plan.StartsAt, end = plan.ExpectedEndAt;
        if (plan.WorkShift is { } shift)
        {
            var shiftStart = BusinessClock.FromLocal(plan.WorkDate.ToDateTime(shift.Start));
            start ??= shiftStart;
            end ??= shiftStart.AddMinutes(shift.DurationMinutes);
        }

        return (start, end);
    }

    /// <summary>
    /// The check-in and check-out a plan shows: its own job periods of the day (from the start of the first to the end of the last, as <see cref="WorkHoursCalculator"/> cuts them); with no
    /// job period on the day at all, the times of the attendance record. A plan the employee was moved off keeps only its own periods.
    /// </summary>
    private static (DateTimeOffset? CheckIn, DateTimeOffset? CheckOut) TimesOf(Guid planId, Attendance? record, IReadOnlyList<WorkAssignment> periods)
    {
        if (periods.Count == 0)
        {
            return (record?.CheckInAt, record?.CheckOutAt);
        }

        var own = periods.Select((p, i) => (Period: p, Index: i)).Where(x => x.Period.WorkDayPlanId == planId).ToList();
        if (own.Count == 0)
        {
            return (null, null);
        }

        var firstOwn = own[0];
        var lastOwn = own[^1];
        var start = firstOwn.Index == 0 ? record?.CheckInAt : firstOwn.Period.StartsAt ?? record?.CheckInAt;
        var next = lastOwn.Index + 1 < periods.Count ? periods[lastOwn.Index + 1].StartsAt : null;
        var end = lastOwn.Period.EndsAt ?? next ?? record?.CheckOutAt;
        return (start, end);
    }

    private static SheetStatus StatusOf(
        AttendanceAbsence? absence, bool onLeave, DateTimeOffset? checkIn, DateTimeOffset? checkOut, DateOnly day, DateTimeOffset? plannedStart, DateOnly today, DateTimeOffset now)
    {
        if (absence is not null)
        {
            return absence.Kind == AbsenceKind.Excused ? SheetStatus.ExcusedLeave : SheetStatus.UnexcusedLeave;
        }

        if (checkIn is not null && checkOut is not null)
        {
            return SheetStatus.Complete;
        }

        if (checkIn is not null || checkOut is not null)
        {
            return SheetStatus.Missing;
        }

        if (onLeave)
        {
            return SheetStatus.ExcusedLeave;
        }

        var started = day < today || (day == today && plannedStart is { } start && now >= start);
        return started ? SheetStatus.NotChecked : SheetStatus.Upcoming;
    }

    private static SheetStatus? DayStatus(IReadOnlyList<SheetCard> cards)
    {
        SheetStatus[] order = [SheetStatus.Missing, SheetStatus.NotChecked, SheetStatus.Complete, SheetStatus.ExcusedLeave, SheetStatus.UnexcusedLeave, SheetStatus.Upcoming];
        return order.Cast<SheetStatus?>().FirstOrDefault(s => cards.Any(c => c.Status == s));
    }

    private sealed record Share(Guid? PlanId, decimal Cong, int Minutes);

    /// <summary>
    /// The công of each job of the day (the table applied to the job's rounded minutes, as payroll does) shared between its periods by their minutes; each period gets its share rounded to two
    /// decimals and the last period of a job the rest, so the shares add up to the công of the job. Minutes are those of the periods.
    /// </summary>
    private static List<Share> Shares(DayHours hours, AttendanceSettingsVersion? settings)
    {
        var shares = new List<Share>();
        foreach (var job in hours.Jobs.Where(j => j.Minutes > 0))
        {
            var cong = AttendanceSettingsVersion.ShiftsOf(settings, job.Minutes);
            var periods = hours.Periods.Where(p => p.JobTypeId == job.JobTypeId && p.Minutes > 0).ToList();
            var raw = periods.Sum(p => p.Minutes);
            var given = 0m;
            for (var i = 0; i < periods.Count; i++)
            {
                var part = i == periods.Count - 1 ? cong - given : Math.Round(cong * periods[i].Minutes / raw, 2, MidpointRounding.AwayFromZero);
                given += part;
                shares.Add(new Share(periods[i].WorkDayPlanId, part, periods[i].Minutes));
            }
        }

        return shares;
    }
}
