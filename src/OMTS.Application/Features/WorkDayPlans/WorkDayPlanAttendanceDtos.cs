namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The attendance QR code of an open session of a work-day plan for one action (owner decisions of 29/11 and 01/12/2026): <paramref name="Action"/> is <c>CheckIn</c> or <c>CheckOut</c>. The app of the
/// person in charge draws <paramref name="Code"/> as a QR code and asks for the next one before <paramref name="ExpiresAt"/> (every <paramref name="LifetimeSeconds"/>). The code dies with its session
/// (<paramref name="SessionId"/>, ending at <paramref name="SessionExpiresAt"/>).
/// </summary>
public sealed record PlanAttendanceCodeView(
    Guid PlanId, string PlanCode, string Action, string Code, DateTimeOffset ExpiresAt, int LifetimeSeconds, Guid SessionId, DateTimeOffset SessionExpiresAt);

/// <summary>
/// The text of the QR code an employee scanned, with the position and the device the scan comes from: <paramref name="ZaloAccessToken"/> and <paramref name="LocationToken"/> are the tokens of
/// <c>getAccessToken()</c> and <c>getLocation()</c> of the Mini App (the server exchanges them), <paramref name="DeviceId"/> is an id the app keeps for the phone (kept hashed).
/// </summary>
public sealed record ScanPlanAttendance(string? Code, string? ZaloAccessToken = null, string? LocationToken = null, string? DeviceId = null);

/// <summary>
/// The time a scan recorded: <paramref name="Action"/> <c>CheckIn</c> or <c>CheckOut</c> on the plan, with MSG-GEN-05 (or MSG-LABOR-12 for a check-out without a check-in). <paramref name="Warning"/> is "Thiếu n người" while the
/// plan is short of people: a warning only, the time is recorded. <paramref name="DistanceMeters"/> is how far from the point of the session the scan was, when it was measured.
/// </summary>
public sealed record PlanAttendanceScanned(
    Guid PlanId, string PlanCode, string Action, DateTimeOffset At, string Message, string MessageCode, string? Warning = null, int? DistanceMeters = null);
