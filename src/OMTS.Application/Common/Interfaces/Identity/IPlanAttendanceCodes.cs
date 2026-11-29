namespace OMTS.Application.Common.Interfaces.Identity;

/// <summary>An attendance code of a work-day plan for one action, valid until <see cref="ExpiresAt"/>.</summary>
/// <param name="Code">The text the app of the person in charge draws as a QR code.</param>
public sealed record PlanAttendanceCode(string Code, DateTimeOffset ExpiresAt);

/// <summary>What a genuine and current plan attendance code stands for: the plan, and a check-in or a check-out.</summary>
public sealed record PlanAttendanceCodeContent(Guid PlanId, bool IsCheckIn);

/// <summary>
/// The attendance code of a work-day plan (owner decision of 29/11/2026, in place of the employee's own code of LABOR-07 on the Mini App): the person in charge of the
/// plan shows it for a check-in or for a check-out, and each confirmed person of the plan scans it. Signed, so it cannot be made up, and replaced every
/// <see cref="Lifetime"/>, so a photo sent to someone who is not there does not work for long.
/// </summary>
public interface IPlanAttendanceCodes
{
    /// <summary>How long a code works: the app of the person in charge shows a new one this often.</summary>
    static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    PlanAttendanceCode Issue(Guid planId, bool isCheckIn);

    /// <summary>The plan and action of a code that is genuine and not expired; null otherwise.</summary>
    PlanAttendanceCodeContent? Read(string? code);
}
