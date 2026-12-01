namespace OMTS.Domain.Enums;

/// <summary>What became of a scan of an attendance code: the time was recorded, or the scan was refused (with a reason code).</summary>
public enum AttendanceScanOutcome
{
    Accepted,
    Refused,
}
