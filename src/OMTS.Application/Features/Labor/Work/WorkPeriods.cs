using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Features.Labor.Work;

/// <summary>
/// The job periods of one employee's day when the day has several work-day plans. A period is only planned work until the person checks in on its plan: until then its start is the planned start, and it takes no
/// time from the plan the person really worked on. The attendance record names the plan of the current (or last) session, and a session always starts after the ones before it, so the periods of plans that come
/// after the session of the record have not started. Work assigned outside the plans has no check-in of its own and always counts.
/// </summary>
public static class WorkPeriods
{
    /// <summary>In time order: the period with no start time is the first of the day.</summary>
    public static List<WorkAssignment> Ordered(IEnumerable<WorkAssignment> periods) => periods.OrderBy(p => p.StartsAt is null ? 0 : 1).ThenBy(p => p.StartsAt).ToList();

    /// <summary>The period that covers <paramref name="at"/>: the last one that starts at or before it, else the first of the day; null when the day has none.</summary>
    public static WorkAssignment? Covering(IEnumerable<WorkAssignment> periods, DateTimeOffset at)
    {
        var ordered = Ordered(periods);
        return ordered.LastOrDefault(p => p.StartsAt is null || p.StartsAt <= at) ?? ordered.FirstOrDefault();
    }

    /// <summary>The plan of the session of the record: the one its check-in named, else the one that covers the check-in. Null with no check-in or no plan.</summary>
    public static Guid? SessionPlanOf(Attendance? record, IEnumerable<WorkAssignment> periods) =>
        record?.CheckInAt is { } checkIn ? record.SessionPlanId ?? Covering(periods, checkIn)?.WorkDayPlanId : null;

    /// <summary>The periods the hours of the day are counted on. A record that names no plan counts all of them.</summary>
    public static List<WorkAssignment> Counted(Attendance? record, IEnumerable<WorkAssignment> periods) =>
        record?.SessionPlanId is { } session ? UpToSession(Ordered(periods), session) : Ordered(periods);

    /// <summary>The periods the person has really started, in time order; none without a check-in.</summary>
    public static List<WorkAssignment> Started(Attendance? record, IEnumerable<WorkAssignment> periods)
    {
        if (record?.CheckInAt is null)
        {
            return [];
        }

        var ordered = Ordered(periods);
        return SessionPlanOf(record, ordered) is { } session ? UpToSession(ordered, session) : ordered.Where(p => p.WorkDayPlanId is null).ToList();
    }

    private static List<WorkAssignment> UpToSession(List<WorkAssignment> ordered, Guid session)
    {
        var last = ordered.FindLastIndex(p => p.WorkDayPlanId == session);
        if (last < 0)
        {
            // The plan of the session was cancelled: the work done on it stays as a period with no plan.
            last = ordered.FindLastIndex(p => p.WorkDayPlanId is null);
        }

        return last < 0 ? ordered : ordered.Where((p, i) => i <= last || p.WorkDayPlanId is null).ToList();
    }

    /// <summary>
    /// The person starts work at <paramref name="at"/> on <paramref name="target"/>, a period not started yet: it starts there, and the planned periods still to come move behind it when their planned start has
    /// passed, so the order of the periods is the order in which they were worked. Call it before the check-in is put on the record.
    /// </summary>
    public static void Start(WorkAssignment target, DateTimeOffset at, Attendance? record, IReadOnlyCollection<WorkAssignment> periods)
    {
        var started = Started(record, periods);
        // The first period of the day keeps no start time: it begins with the check-in of the record.
        if (started.Count > 0 || target.StartsAt is not null)
        {
            target.StartsAt = at;
        }

        PushBehind(at, periods.Where(p => !ReferenceEquals(p, target) && !started.Contains(p)));
    }

    /// <summary>Moves the plan periods not started yet behind a session that starts at <paramref name="at"/>.</summary>
    public static void PushBehind(DateTimeOffset at, IEnumerable<WorkAssignment> waiting)
    {
        foreach (var period in waiting.Where(p => p.WorkDayPlanId is not null && (p.StartsAt is null || p.StartsAt <= at)).ToList())
        {
            var planned = period.WorkDayPlan?.StartsAt;
            period.StartsAt = planned > at ? planned : at.AddMinutes(1);
        }
    }

    /// <summary>When a new plan period starts on a day: the planned start, but on a day with a check-in never before the last check-out (or now, for a person at work), so it stays behind the work already done.</summary>
    public static DateTimeOffset? PlannedStart(DateTimeOffset? planned, Attendance? record, DateTimeOffset now)
    {
        if (record?.CheckInAt is null)
        {
            return planned;
        }

        var earliest = record.CheckOutAt ?? now;
        return planned > earliest ? planned : earliest;
    }

    /// <summary>
    /// The check-in and check-out of one plan: its own periods of the day, from the start of the first to the end of the last, as <see cref="WorkHoursCalculator"/> cuts them. Nothing for a plan the person has not
    /// started. With no job period on the day at all, the times of the attendance record.
    /// </summary>
    public static (DateTimeOffset? CheckIn, DateTimeOffset? CheckOut) TimesOf(Guid planId, Attendance? record, IReadOnlyCollection<WorkAssignment> periods)
    {
        if (periods.Count == 0)
        {
            return (record?.CheckInAt, record?.CheckOutAt);
        }

        var counted = Counted(record, periods);
        var first = counted.FindIndex(p => p.WorkDayPlanId == planId);
        var last = counted.FindLastIndex(p => p.WorkDayPlanId == planId);
        // A day with only a check-out has no session yet: its time belongs to the first period.
        if (first < 0 || record is null || record.CheckInAt is null && first > 0)
        {
            return (null, null);
        }

        // A person still at work, checked in without naming a plan: the plans after the one that covers the check-in have not started.
        if (record is { CheckInAt: not null, CheckOutAt: null } && Started(record, periods).All(p => p.WorkDayPlanId != planId))
        {
            return (null, null);
        }

        var start = first == 0 ? record.CheckInAt : counted[first].StartsAt ?? record.CheckInAt;
        var next = last + 1 < counted.Count ? counted[last + 1].StartsAt : null;
        return (start, counted[last].EndsAt ?? next ?? record.CheckOutAt);
    }
}
