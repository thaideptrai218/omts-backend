using OMTS.Application.Features.Labor.Work;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.UnitTests.Features.Labor;

/// <summary>The hours to công table: the worked minutes of a job on a day find their row, and the rows converted from the earlier "shift length and tolerance" rule count the same.</summary>
public sealed class AttendanceTierTests
{
    private static readonly DateOnly Day = new(2026, 9, 10);

    private static DateTimeOffset At(string time) => new(Day.ToDateTime(TimeOnly.Parse(time)), TimeSpan.FromHours(7));

    private static AttendanceSettingsVersion Settings(int shiftMinutes = 180, int tolerance = 15) => new()
    {
        EffectiveFrom = new DateOnly(2026, 1, 1),
        BreakStart = new TimeOnly(11, 30),
        BreakEnd = new TimeOnly(12, 30),
        Tiers = AttendanceTierRules.Convert(shiftMinutes, tolerance).ToList(),
    };

    /// <summary>The công of a day of one job from the check-in to the check-out, through the same hours the payroll uses.</summary>
    private static decimal ShiftsOf(string checkIn, string checkOut, AttendanceSettingsVersion? settings)
    {
        var assignment = new WorkAssignment { JobTypeId = Guid.NewGuid(), Date = Day };
        var hours = WorkHoursCalculator.Calculate(At(checkIn), At(checkOut), [assignment], settings);
        return AttendanceSettingsVersion.ShiftsOf(settings, hours.Jobs.Sum(j => j.Minutes));
    }

    /// <summary>The rule every version followed before the table existed.</summary>
    private static decimal OldRule(int workedMinutes, int shiftMinutes, int tolerance) =>
        workedMinutes <= 0 ? 0 : Math.Floor((workedMinutes + tolerance) / (decimal)shiftMinutes / 0.5m) * 0.5m;

    [Theory]
    [InlineData("07:00", "18:00", 3.0)]
    [InlineData("05:00", "17:00", 3.5)]
    [InlineData("07:00", "15:50", 2.5)]
    [InlineData("07:10", "17:00", 3.0)]
    public void The_shifts_of_a_day_with_a_break_of_one_hour_and_the_default_table(string checkIn, string checkOut, double shifts) =>
        Assert.Equal((decimal)shifts, ShiftsOf(checkIn, checkOut, Settings()));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(74, 0)]
    [InlineData(75, 0.5)]
    [InlineData(164, 0.5)]
    [InlineData(165, 1.0)]
    [InlineData(254, 1.0)]
    [InlineData(255, 1.5)]
    [InlineData(344, 1.5)]
    [InlineData(345, 2.0)]
    [InlineData(600, 3.0)]
    public void Worked_minutes_become_shifts_in_half_steps_with_the_default_table(int minutes, double shifts) =>
        Assert.Equal((decimal)shifts, AttendanceSettingsVersion.ShiftsOf(null, minutes));

    [Theory]
    [InlineData(180, 15)]
    [InlineData(240, 0)]
    [InlineData(480, 30)]
    [InlineData(60, 30)]
    [InlineData(45, 10)]
    [InlineData(31, 7)]
    public void The_converted_rows_count_the_same_as_the_shift_length_and_tolerance_they_came_from(int shiftMinutes, int tolerance)
    {
        var tiers = AttendanceTierRules.Convert(shiftMinutes, tolerance);

        for (var minutes = -5; minutes <= AttendanceTierRules.ConvertedUpToMinutes; minutes++)
        {
            Assert.True(
                OldRule(minutes, shiftMinutes, tolerance) == AttendanceTierRules.ShiftsOf(tiers, minutes),
                $"{minutes} minutes with a shift of {shiftMinutes} and a tolerance of {tolerance}");
        }
    }

    [Fact]
    public void The_converted_rows_follow_each_other_and_pass_the_checks_of_a_saved_table()
    {
        var tiers = AttendanceTierRules.Convert(180, 15);

        Assert.Equal((75, 165, 0.5m), (tiers[0].FromMinutes, tiers[0].ToMinutes, tiers[0].Shifts));
        Assert.Null(tiers[^1].ToMinutes);
        Assert.Null(AttendanceTierRules.Invalid(tiers.Select(t => (t.FromMinutes, t.ToMinutes, t.Shifts)).ToList()));
    }

    [Fact]
    public void A_version_with_no_rows_counts_by_the_default_table()
    {
        var settings = new AttendanceSettingsVersion();

        Assert.Equal(1.0m, AttendanceSettingsVersion.ShiftsOf(settings, 200));
    }

    [Fact]
    public void A_row_holds_its_first_minute_and_not_its_last()
    {
        var settings = new AttendanceSettingsVersion
        {
            Tiers =
            [
                new AttendanceTier { FromMinutes = 120, ToMinutes = 300, Shifts = 0.5m },
                new AttendanceTier { FromMinutes = 300, ToMinutes = null, Shifts = 1.0m },
            ],
        };

        Assert.Equal(0m, AttendanceSettingsVersion.ShiftsOf(settings, 119));
        Assert.Equal(0.5m, AttendanceSettingsVersion.ShiftsOf(settings, 120));
        Assert.Equal(0.5m, AttendanceSettingsVersion.ShiftsOf(settings, 299));
        Assert.Equal(1.0m, AttendanceSettingsVersion.ShiftsOf(settings, 300));
        Assert.Equal(1.0m, AttendanceSettingsVersion.ShiftsOf(settings, 1000));
    }

    [Fact]
    public void A_table_with_a_longer_shift_and_no_tolerance_counts_by_its_own_rows()
    {
        var settings = Settings(shiftMinutes: 240, tolerance: 0);

        Assert.Equal(1.5m, AttendanceSettingsVersion.ShiftsOf(settings, 360));
        Assert.Equal(1.0m, AttendanceSettingsVersion.ShiftsOf(settings, 359));
    }

    [Theory]
    [InlineData(null, "Tiers")]
    [InlineData("0-60:1,60-:0.5", "Tier shifts")]
    [InlineData("0-60:1,60-:1", "Tier shifts")]
    [InlineData("0-60:0.3,60-:1", "Tier shifts")]
    [InlineData("0-60:0.5,70-:1", "Tier minutes")]
    [InlineData("0-60:0.5,50-:1", "Tier minutes")]
    [InlineData("0-60:0.5,60-90:1", "Tier minutes")]
    [InlineData("30-30:0.5,30-:1", "Tier minutes")]
    [InlineData("0-:0.5", null)]
    [InlineData("60-120:0.5,120-:1", null)]
    public void A_saved_table_is_in_order_without_gaps_or_overlaps_and_its_cong_grow_in_half_steps(string? rows, string? invalid)
    {
        List<(int From, int? To, decimal Shifts)> parsed = rows is null
            ? []
            : rows.Split(',').Select(r =>
            {
                var (range, shifts) = (r.Split(':')[0], decimal.Parse(r.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture));
                var ends = range.Split('-');
                return (int.Parse(ends[0]), ends[1].Length == 0 ? (int?)null : int.Parse(ends[1]), shifts);
            }).ToList();

        Assert.Equal(invalid, AttendanceTierRules.Invalid(parsed));
    }
}
