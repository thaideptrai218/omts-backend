using OMTS.Domain.Common;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// One scan of the attendance code of a session by an employee, kept whether it recorded a time or not: the evidence of an accepted scan (distance, device) and the log of a refused one (reason code), which the
/// attendance sheet shows as "Nghi vấn". The device is kept as a hash only.
/// </summary>
public class AttendanceScanAttempt : AuditableEntity
{
    public Guid SessionId { get; set; }
    public AttendanceSession Session { get; set; } = null!;

    /// <summary>The plan, the action and the day of the session, copied so the sheet reads the attempts of a period without the sessions.</summary>
    public Guid WorkDayPlanId { get; set; }
    public WorkDayPlan WorkDayPlan { get; set; } = null!;
    public bool IsCheckIn { get; set; }
    public DateOnly Date { get; set; }

    public Guid EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;

    public DateTimeOffset At { get; set; }

    /// <summary>The position of the employee when it was known (a scan without a position has none).</summary>
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }

    /// <summary>Metres from the point of the session, when both positions are known.</summary>
    public int? DistanceMeters { get; set; }

    /// <summary>SHA-256 of the device id of the app, as 64 hex characters.</summary>
    public string? DeviceHash { get; set; }

    /// <summary>The Zalo user the access token of the scan belonged to (checked against the Zalo id of the employee account), when it was exchanged.</summary>
    public string? ZaloUserId { get; set; }

    public AttendanceScanOutcome Outcome { get; set; }

    /// <summary>LOCATION_REQUIRED, TOO_FAR, DEVICE_USED, SESSION_CLOSED, CODE_EXPIRED or NOT_MEMBER for a refused scan; null for an accepted one.</summary>
    public string? ReasonCode { get; set; }
}
