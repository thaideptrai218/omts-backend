using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// One row of the table that turns the worked minutes of a job on a day into công: from <see cref="FromMinutes"/> (inclusive) to below <see cref="ToMinutes"/> it is <see cref="Shifts"/> công.
/// The last row of a version has no upper end. Below the first row a job counts no công.
/// </summary>
public class AttendanceTier : AuditableEntity
{
    public const decimal Step = 0.5m;
    public const int MaxTiers = 60;
    public const int MaxMinutes = 24 * 60;
    public const decimal MaxShifts = 24m;

    public Guid VersionId { get; set; }
    public AttendanceSettingsVersion Version { get; set; } = null!;

    public int FromMinutes { get; set; }

    /// <summary>Exclusive; null on the last row.</summary>
    public int? ToMinutes { get; set; }

    /// <summary>In steps of 0.5.</summary>
    public decimal Shifts { get; set; }
}
