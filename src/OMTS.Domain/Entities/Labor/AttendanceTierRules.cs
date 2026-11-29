namespace OMTS.Domain.Entities.Labor;

/// <summary>The rows of one version: how they are checked, how a number of minutes finds its công, and the rows that give the same công as the earlier "shift length and tolerance" rule.</summary>
public static class AttendanceTierRules
{
    /// <summary>The length and tolerance every version had before the table existed.</summary>
    public const int DefaultShiftMinutes = 180;
    public const int DefaultToleranceMinutes = 15;

    /// <summary>The longest day the converted rows spell out; a longer day stays at the last row.</summary>
    public const int ConvertedUpToMinutes = 12 * 60;

    /// <summary>The công of <paramref name="workedMinutes"/>: the row that holds them, 0 below the first row.</summary>
    public static decimal ShiftsOf(IEnumerable<AttendanceTier> tiers, int workedMinutes)
    {
        if (workedMinutes <= 0)
        {
            return 0;
        }

        var tier = tiers.Where(t => t.FromMinutes <= workedMinutes).MaxBy(t => t.FromMinutes);
        return tier is not null && (tier.ToMinutes is null || workedMinutes < tier.ToMinutes) ? tier.Shifts : 0;
    }

    /// <summary>What a day before the first version (or a version without rows) counts: the default shift length and tolerance as rows.</summary>
    public static IReadOnlyList<AttendanceTier> Default { get; } = Convert(DefaultShiftMinutes, DefaultToleranceMinutes);

    /// <summary>
    /// The rows that count the same as <c>floor((minutes + tolerance) / shiftMinutes / 0.5) * 0.5</c> up to <see cref="ConvertedUpToMinutes"/>: each half công starts at
    /// <c>k * shiftMinutes / 2 - tolerance</c> minutes, rounded up to a whole minute.
    /// </summary>
    public static IReadOnlyList<AttendanceTier> Convert(int shiftMinutes, int toleranceMinutes)
    {
        var starts = new List<(int From, decimal Shifts)>();
        for (var k = 1; ; k++)
        {
            var from = Math.Max(0, (k * shiftMinutes + 1) / 2 - toleranceMinutes);
            if (k > 1 && from > ConvertedUpToMinutes)
            {
                break;
            }

            starts.Add((from, k * AttendanceTier.Step));
        }

        return starts.Select((s, i) => new AttendanceTier { FromMinutes = s.From, ToMinutes = i + 1 < starts.Count ? starts[i + 1].From : null, Shifts = s.Shifts }).ToList();
    }

    /// <summary>
    /// The first problem of the rows as the name of the field, or null when they are right: in order, each starting where the one before ends, the last open ended,
    /// the công in steps of 0.5 and growing.
    /// </summary>
    public static string? Invalid(IReadOnlyList<(int From, int? To, decimal Shifts)> tiers)
    {
        if (tiers.Count is 0 or > AttendanceTier.MaxTiers)
        {
            return "Tiers";
        }

        for (var i = 0; i < tiers.Count; i++)
        {
            var (from, to, shifts) = tiers[i];
            var last = i == tiers.Count - 1;
            if (from < 0 || from > AttendanceTier.MaxMinutes || to is { } end && (end <= from || end > AttendanceTier.MaxMinutes) || to is null != last || i > 0 && from != tiers[i - 1].To)
            {
                return "Tier minutes";
            }

            var halves = shifts / AttendanceTier.Step;
            if (shifts is <= 0 or > AttendanceTier.MaxShifts || halves != decimal.Truncate(halves) || i > 0 && shifts <= tiers[i - 1].Shifts)
            {
                return "Tier shifts";
            }
        }

        return null;
    }
}
