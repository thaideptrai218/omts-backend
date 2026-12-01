namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The attendance QR code of a work-day plan for one action (owner decision of 29/11/2026): <paramref name="Action"/> is <c>CheckIn</c> or <c>CheckOut</c>. The app of the
/// person in charge draws <paramref name="Code"/> as a QR code and asks for the next one before <paramref name="ExpiresAt"/> (every <paramref name="LifetimeSeconds"/>).
/// </summary>
public sealed record PlanAttendanceCodeView(Guid PlanId, string PlanCode, string Action, string Code, DateTimeOffset ExpiresAt, int LifetimeSeconds);

/// <summary>The text of the QR code an employee scanned.</summary>
public sealed record ScanPlanAttendance(string? Code);

/// <summary>
/// The time a scan recorded: <paramref name="Action"/> <c>CheckIn</c> or <c>CheckOut</c> on the plan, with MSG-GEN-05 (or MSG-LABOR-12 for a check-out without a check-in). <paramref name="Warning"/> is "Thiếu n người" while the
/// plan is short of people: a warning only, the time is recorded.
/// </summary>
public sealed record PlanAttendanceScanned(Guid PlanId, string PlanCode, string Action, DateTimeOffset At, string Message, string MessageCode, string? Warning = null);
