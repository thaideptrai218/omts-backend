namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>A position the browser of the web app gave (<c>navigator.geolocation</c>): <paramref name="Accuracy"/> in metres.</summary>
public sealed record BrowserLocation(decimal? Lat, decimal? Lng, decimal? Accuracy);

/// <summary>
/// Opening a session. <paramref name="Action"/> is <c>CheckIn</c> or <c>CheckOut</c>. The position of the person who opens it comes from Zalo (<paramref name="ZaloAccessToken"/> and
/// <paramref name="LocationToken"/> of the Mini App, exchanged by the server) or, on the web, from <paramref name="BrowserLocation"/>; Zalo wins when both are sent.
/// </summary>
public sealed record OpenAttendanceSessionRequest(string? Action, string? ZaloAccessToken = null, string? LocationToken = null, BrowserLocation? BrowserLocation = null);

/// <summary>
/// An attendance session as the screen of the person in charge reads it. <c>isOpen</c> is false once it ended or was closed. <c>locationSource</c> is <c>Zalo</c> or <c>Browser</c> (null when no position
/// was asked for); <c>memberCount</c> the confirmed people of the plan, <c>scannedCount</c> those whose time the session recorded. <c>canExtend</c>: the session is open and another extension of the session
/// minutes keeps it within 4 hours of its opening. <c>allowedMeters</c>: how far from the point of the session a scan may be (the radius plus the accuracy of the position, or the GPS allowance when it has none).
/// </summary>
public sealed record AttendanceSessionView(
    Guid Id, Guid PlanId, string PlanCode, string Action, DateTimeOffset OpenedAt, DateTimeOffset ExpiresAt, DateTimeOffset? ClosedAt, bool IsOpen, string? OpenedBy, string? LocationSource,
    int? AccuracyMeters, int RadiusMeters, int GpsAllowanceMeters, bool RequireLocation, int MemberCount, int ScannedCount, bool CanExtend, int AllowedMeters);

/// <summary>A new session with its first code.</summary>
public sealed record AttendanceSessionOpened(AttendanceSessionView Session, PlanAttendanceCodeView Code);

/// <summary>A person whose time the session recorded, with how far from the point of the session the scan was.</summary>
public sealed record AttendanceScannedPerson(Guid ScanAttemptId, Guid EmployeeId, string? Code, string Name, DateTimeOffset At, int? DistanceMeters);

/// <summary>A scan the session refused: who, when, why (<c>reasonCode</c> and its text) and how far when it was known.</summary>
public sealed record AttendanceRefusedScan(Guid ScanAttemptId, Guid EmployeeId, string? Code, string Name, string? PhoneNumber, DateTimeOffset At, string ReasonCode, string Reason, int? DistanceMeters);

/// <summary>The session with who scanned and who was refused; <paramref name="Code"/> is the current code while the session is open.</summary>
public sealed record AttendanceSessionLive(
    AttendanceSessionView Session, PlanAttendanceCodeView? Code, IReadOnlyList<AttendanceScannedPerson> Scanned, IReadOnlyList<AttendanceRefusedScan> Refused);

/// <summary>
/// The request an employee can send from a refused scan, in the shape of <c>POST api/me/leave-requests</c>: <paramref name="Type"/> <c>MissedCheckIn</c> or <c>MissedCheckOut</c>, the <paramref name="Day"/> and
/// <paramref name="RequestedTime"/> (<c>HH:mm</c>) of the scan, <paramref name="ScanAttemptId"/> to send as <c>scanAttemptId</c>, and a suggestion for the reason the employee writes.
/// </summary>
public sealed record AttendanceRequestDraft(
    string Type, DateOnly Day, string RequestedTime, Guid ScanAttemptId, Guid PlanId, string PlanCode, string ReasonCode, string ReasonPlaceholder, int? DistanceMeters);

/// <summary>The note the person in charge adds when recording a time by hand (required after a refused scan of the same person).</summary>
public sealed record RecordMemberAttendanceRequest(string? Reason);
