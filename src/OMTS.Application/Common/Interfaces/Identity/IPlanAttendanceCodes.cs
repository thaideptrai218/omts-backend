namespace OMTS.Application.Common.Interfaces.Identity;

/// <summary>An attendance code of a session of a work-day plan for one action, valid until <see cref="ExpiresAt"/>.</summary>
/// <param name="Code">The text the app of the person in charge draws as a QR code.</param>
public sealed record PlanAttendanceCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>
/// What a genuine plan attendance code stands for: the plan, a check-in or a check-out, and the session it was issued for. <paramref name="Expired"/> is true for a genuine code that is past its expiry and the
/// grace after it: the scan is refused, and the session it names is still known so the refusal can be kept.
/// </summary>
public sealed record PlanAttendanceCodeContent(Guid PlanId, bool IsCheckIn, Guid SessionId, bool Expired = false);

/// <summary>
/// The attendance code of a session of a work-day plan (owner decisions of 29/11/2026 and 01/12/2026, in place of the employee's own code of LABOR-07 on the Mini App): the person in charge of the plan shows it for a
/// check-in or for a check-out while the session is open, and each confirmed person of the plan scans it. Signed, so it cannot be made up, bound to its session, so it dies with it, and replaced every
/// <see cref="Lifetime"/>, so a photo sent to someone who is not there does not work for long.
/// </summary>
public interface IPlanAttendanceCodes
{
    /// <summary>How long a code works: the app of the person in charge shows a new one this often.</summary>
    static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    /// <summary>How long after its expiry a code is still taken, for the time a scan takes to arrive.</summary>
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

    PlanAttendanceCode Issue(Guid planId, Guid sessionId, bool isCheckIn);

    /// <summary>The plan, action and session of a code that is genuine; null otherwise. A code past its expiry and grace is returned with <see cref="PlanAttendanceCodeContent.Expired"/> set.</summary>
    PlanAttendanceCodeContent? Read(string? code);
}
