using OMTS.Domain.Common;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// An attendance session of a work-day plan: the person in charge (or the Owner) opens it for the check-in or the check-out of the day at the place of the work, and only while it is open does a scan of the
/// plan's code record a time. It keeps the position of the person who opened it (the point the scanners are measured from), when it ends (a few minutes after it opened, extended or closed early), and
/// the radius and the location rule in force when it opened, so a later change of the settings does not change a session in use. Positions are kept for sessions and scans only, never followed.
/// </summary>
public class AttendanceSession : AuditableEntity
{
    public Guid WorkDayPlanId { get; set; }
    public WorkDayPlan WorkDayPlan { get; set; } = null!;

    /// <summary>True for the check-in of the day, false for the check-out.</summary>
    public bool IsCheckIn { get; set; }

    public Guid OpenedByAccountId { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The position of the person who opened the session; null only when the cooperative does not require a location.</summary>
    public decimal? OriginLatitude { get; set; }
    public decimal? OriginLongitude { get; set; }

    /// <summary>The accuracy in metres the position was given with (a browser gives it, Zalo does not).</summary>
    public int? AccuracyMeters { get; set; }

    public AttendanceLocationSource? LocationSource { get; set; }

    /// <summary>The radius of the cooperative settings when the session opened.</summary>
    public int RadiusMeters { get; set; }

    /// <summary>The allowance for the accuracy of the position of a session that has none, of the cooperative settings when the session opened.</summary>
    public int GpsAllowanceMeters { get; set; }

    /// <summary>Whether a scan needed a position when the session opened.</summary>
    public bool RequireLocation { get; set; }

    /// <summary>Set when the session was closed before it ended, or when it had ended and a new one was opened.</summary>
    public DateTimeOffset? ClosedAt { get; set; }

    public bool IsOpenAt(DateTimeOffset now) => ClosedAt is null && ExpiresAt > now;
}
