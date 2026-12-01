using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Common.Interfaces.Persistence;

/// <summary>The attendance sessions of work-day plans and the scans made in them (the evidence and the log of refused scans).</summary>
public interface IAttendanceSessionRepository
{
    /// <summary>The session, tracked.</summary>
    Task<AttendanceSession?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The session of the plan for the action that was not closed (it may have ended), tracked; at most one exists.</summary>
    Task<AttendanceSession?> FindUnclosedAsync(Guid planId, bool isCheckIn, CancellationToken cancellationToken);

    /// <summary>The scans of the session with their employee, untracked, oldest first.</summary>
    Task<IReadOnlyList<AttendanceScanAttempt>> ListOfSessionAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>Whether a scan of this device already recorded a time of another employee in the session.</summary>
    Task<bool> DeviceUsedByAnotherAsync(Guid sessionId, string deviceHash, Guid employeeId, CancellationToken cancellationToken);

    /// <summary>The scan with its plan, untracked.</summary>
    Task<AttendanceScanAttempt?> GetAttemptAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The refused scans of the employee on the plan, untracked, oldest first.</summary>
    Task<IReadOnlyList<AttendanceScanAttempt>> ListRefusedOfPlanAsync(Guid employeeId, Guid planId, CancellationToken cancellationToken);

    /// <summary>The scans of these employees on the days of the range with their session, untracked, oldest first.</summary>
    Task<IReadOnlyList<AttendanceScanAttempt>> ListForSheetAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>The approved requests of these employees for the days of the range that answer a refused scan, with the scan and its session, untracked.</summary>
    Task<IReadOnlyList<EmployeeRequest>> ListApprovedWithScanAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>Clears the coordinates of the sessions opened and of the scans made before <paramref name="cutoff"/>, keeping the distances; answers how many rows it changed. Saves by itself (a job).</summary>
    Task<int> ClearCoordinatesBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);

    void Add(AttendanceSession session);

    void Add(AttendanceScanAttempt attempt);
}
