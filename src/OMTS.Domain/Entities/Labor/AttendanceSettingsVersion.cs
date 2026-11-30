using OMTS.Domain.Common;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// The break, the rounding of worked hours, which hours are counted and the table of hours to công from a date (LABOR-15, BR-LABOR-05): the hours and công of a day use the settings in
/// force on that day, and the earlier settings stay. Before the first row there is no break, no rounding, the actual hours count and the default table (<see cref="AttendanceTierRules.Default"/>) applies.
/// </summary>
public class AttendanceSettingsVersion : AuditableEntity
{
    public DateOnly EffectiveFrom { get; set; }

    /// <summary>Both times or neither: no break. Used for work-day plans without a work shift; a plan with a shift takes the break minutes of its shift.</summary>
    public TimeOnly? BreakStart { get; set; }
    public TimeOnly? BreakEnd { get; set; }

    public AttendanceRoundingUnit RoundingUnit { get; set; }

    public HoursCountedMode HoursCounted { get; set; } = HoursCountedMode.Actual;

    /// <summary>The hours to công table.</summary>
    public ICollection<AttendanceTier> Tiers { get; set; } = [];

    public Guid EnteredByAccountId { get; set; }

    /// <summary>The settings of <paramref name="day"/>: the latest from that day or before; null means no break and no rounding.</summary>
    public static AttendanceSettingsVersion? EffectiveOn(IEnumerable<AttendanceSettingsVersion> versions, DateOnly day) =>
        versions.Where(v => v.EffectiveFrom <= day).MaxBy(v => v.EffectiveFrom);

    /// <summary>The công of the worked minutes of a job on a day under <paramref name="settings"/> (null: the default table).</summary>
    public static decimal ShiftsOf(AttendanceSettingsVersion? settings, int workedMinutes) =>
        AttendanceTierRules.ShiftsOf(settings is { Tiers.Count: > 0 } ? settings.Tiers : AttendanceTierRules.Default, workedMinutes);
}
