using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// What backs a recorded time: the scan of the attendance code that recorded it (accepted), or the refused scan an approved request of the employee answers. <paramref name="LocationSource"/> is <c>Zalo</c> or
/// <c>Browser</c>, where the session got its position from; <paramref name="DeviceLabel"/> is a short name of the hashed device (<c>#a1b2c3</c>); <paramref name="SessionOpenedBy"/> who opened the session.
/// </summary>
public sealed record AttendanceEvidence(
    Guid ScanAttemptId, bool Accepted, DateTimeOffset At, int? DistanceMeters, string? LocationSource, string? DeviceLabel, string? SessionOpenedBy, Guid SessionId, string? ReasonCode);

/// <summary>A scan of an attendance code that was refused, as the sheet and the plan show it under the cell of the person: <paramref name="Action"/> is <c>CheckIn</c> or <c>CheckOut</c>.</summary>
public sealed record RefusedScanView(Guid Id, DateTimeOffset At, string Action, string ReasonCode, string Reason, int? DistanceMeters, string? DeviceLabel);

/// <summary>
/// The evidence of the times of a set of employees, read once and looked up by employee, plan and day: the scans of their attendance sessions, and the approved requests that answer a refused scan. A cell is
/// "Nghi vấn" (<see cref="RefusedOf"/> is not empty) when a scan for it was refused for a reason that points at the scan, whatever recorded the time after it (a new scan, the person in charge by hand, a request).
/// </summary>
internal sealed class AttendanceEvidenceIndex
{
    public static readonly AttendanceEvidenceIndex Empty = new([], [], new Dictionary<Guid, string>());

    private readonly ILookup<(Guid EmployeeId, Guid PlanId, DateOnly Day), AttendanceScanAttempt> attempts;
    private readonly ILookup<(Guid EmployeeId, Guid PlanId, DateOnly Day), EmployeeRequest> requests;
    private readonly IReadOnlyDictionary<Guid, string> openers;

    /// <param name="scans">The scans of the employees on the days shown, each with its session.</param>
    /// <param name="approved">The approved requests of those days that answer a refused scan, each with the scan and its session.</param>
    /// <param name="openerNames">The display name of each account that opened a session.</param>
    public AttendanceEvidenceIndex(IReadOnlyList<AttendanceScanAttempt> scans, IReadOnlyList<EmployeeRequest> approved, IReadOnlyDictionary<Guid, string> openerNames)
    {
        attempts = scans.ToLookup(a => (a.EmployeeId, a.WorkDayPlanId, a.Date));
        requests = approved.Where(r => r.ScanAttempt is not null).ToLookup(r => (r.EmployeeId, r.ScanAttempt!.WorkDayPlanId, r.FromDate));
        openers = openerNames;
    }

    /// <summary>Reads the evidence of the employees on the days of the range.</summary>
    public static async Task<AttendanceEvidenceIndex> LoadAsync(
        IAttendanceSessionRepository sessions, IAccountRepository accounts, IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var scans = await sessions.ListForSheetAsync(employeeIds, from, to, cancellationToken);
        var approved = await sessions.ListApprovedWithScanAsync(employeeIds, from, to, cancellationToken);
        var openerIds = scans.Select(a => a.Session.OpenedByAccountId).Concat(approved.Select(r => r.ScanAttempt!.Session.OpenedByAccountId)).Distinct().ToList();
        var names = openerIds.Count == 0 ? new Dictionary<Guid, string>() : await accounts.GetDisplayNamesAsync(openerIds, cancellationToken);
        return new AttendanceEvidenceIndex(scans, approved, names);
    }

    /// <summary>The evidence of the check-in or check-out of the person on the plan: the last accepted scan, else the scan an approved request answers; null when the time was not scanned.</summary>
    public AttendanceEvidence? EvidenceOf(Guid employeeId, Guid planId, DateOnly day, bool isCheckIn)
    {
        var accepted = attempts[(employeeId, planId, day)].LastOrDefault(a => a.IsCheckIn == isCheckIn && a.Outcome == AttendanceScanOutcome.Accepted);
        if (accepted is not null)
        {
            return Of(accepted, accepted: true);
        }

        var type = isCheckIn ? EmployeeRequestType.MissedCheckIn : EmployeeRequestType.MissedCheckOut;
        var request = requests[(employeeId, planId, day)].LastOrDefault(r => r.Type == type && r.ScanAttempt!.IsCheckIn == isCheckIn);
        return request is null ? null : Of(request.ScanAttempt!, accepted: false);
    }

    /// <summary>The refused scans of the person for the plan and day that make the cell suspicious, oldest first.</summary>
    public IReadOnlyList<RefusedScanView> RefusedOf(Guid employeeId, Guid planId, DateOnly day) =>
        attempts[(employeeId, planId, day)].Where(a => a.Outcome == AttendanceScanOutcome.Refused && AttendanceScanReasons.IsSuspicious(a.ReasonCode))
            .Select(a => new RefusedScanView(
                a.Id, a.At, a.IsCheckIn ? WorkDayPlanAttendanceService.CheckInAction : WorkDayPlanAttendanceService.CheckOutAction, a.ReasonCode ?? string.Empty,
                AttendanceScanReasons.Label(a.ReasonCode), a.DistanceMeters, DeviceOf(a)))
            .ToList();

    /// <summary>The scan stays the evidence of a time unless the person in charge typed over it: the attendance record shows that time, recorded by hand or as a correction.</summary>
    internal static AttendanceEvidence? Backed(AttendanceEvidence? evidence, DateTimeOffset? shown, DateTimeOffset? recorded, AttendanceMethod? method) =>
        evidence is not null && recorded == shown && method is AttendanceMethod.Manual or AttendanceMethod.Correction or AttendanceMethod.CrewStart ? null : evidence;

    /// <summary>How a time was recorded, as the sheet names it: <c>QR</c>, <c>Manual</c>, <c>Request</c>, <c>Correction</c>, <c>CrewStart</c>; null when it was not recorded.</summary>
    public static string? MethodName(AttendanceMethod? method) => method switch
    {
        AttendanceMethod.QrCode or AttendanceMethod.PlanCode => "QR",
        null => null,
        var other => other.ToString(),
    };

    private AttendanceEvidence Of(AttendanceScanAttempt attempt, bool accepted) => new(
        attempt.Id, accepted, attempt.At, attempt.DistanceMeters, attempt.Session.LocationSource?.ToString(), DeviceOf(attempt),
        openers.GetValueOrDefault(attempt.Session.OpenedByAccountId), attempt.SessionId, attempt.ReasonCode);

    private static string? DeviceOf(AttendanceScanAttempt attempt) => string.IsNullOrEmpty(attempt.DeviceHash) ? null : AttendanceLocationRules.DeviceLabel(attempt.DeviceHash);
}
