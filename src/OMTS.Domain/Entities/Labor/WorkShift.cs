using OMTS.Domain.Common;
using OMTS.Domain.Entities.Farming;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// A named work shift of the farm (Sáng, Chiều, Ca đêm): the hours it runs, the break inside it and the time of day the people may check in. An end at or before the start means the shift
/// ends the next day. A work-day plan may name one; it then starts and ends by the shift, the break is the shift's own, and a check-in by the code of the plan is accepted only inside the check-in window.
/// </summary>
public class WorkShift : AuditableEntity
{
    public const int MaxName = 100;
    public const int MaxBreakMinutes = 480;

    public string Name { get; set; } = string.Empty;

    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }

    /// <summary>Minutes of the shift that are not worked; taken off the worked time of a plan with this shift.</summary>
    public int BreakMinutes { get; set; }

    /// <summary>The time of day check-in is accepted from and until; the window may run past midnight.</summary>
    public TimeOnly CheckInFrom { get; set; }
    public TimeOnly CheckInTo { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>The zones the shift applies to; none means every zone.</summary>
    public ICollection<WorkShiftZone> Zones { get; set; } = [];

    public bool EndsNextDay => End <= Start;

    /// <summary>The length of the shift in minutes, break included.</summary>
    public int DurationMinutes => (int)(End.ToTimeSpan() - Start.ToTimeSpan()).TotalMinutes + (EndsNextDay ? 1440 : 0);

    /// <summary>Whether a check-in at this time of day is inside the check-in window.</summary>
    public bool AllowsCheckInAt(TimeOnly time) => CheckInFrom <= CheckInTo ? time >= CheckInFrom && time <= CheckInTo : time >= CheckInFrom || time <= CheckInTo;

    /// <summary>Whether the shift applies to the zone: it names no zone, or names this one.</summary>
    public bool AppliesTo(Guid zoneId) => Zones.Count == 0 || Zones.Any(z => z.ZoneId == zoneId);
}

/// <summary>A zone a <see cref="WorkShift"/> applies to.</summary>
public class WorkShiftZone : AuditableEntity
{
    public Guid WorkShiftId { get; set; }
    public WorkShift WorkShift { get; set; } = null!;

    public Guid ZoneId { get; set; }
    public FarmingZone Zone { get; set; } = null!;
}
