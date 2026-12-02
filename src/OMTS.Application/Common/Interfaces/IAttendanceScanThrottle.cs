namespace OMTS.Application.Common.Interfaces;

/// <summary>Limits how often one employee may scan an attendance code, so the location exchange with Zalo cannot be pumped. The limit lives in the API (<c>RateLimits:AttendanceScansPerMinute</c>).</summary>
public interface IAttendanceScanThrottle
{
    /// <summary>True when the employee may scan now; false once they used their scans of the minute.</summary>
    bool TryAcquire(Guid employeeId);
}
