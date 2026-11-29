using OMTS.Application.Common.Results;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Costs;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Labor;

/// <summary>
/// Work shifts: the hours of a plan that has a shift (the break of the shift, only the hours inside it, a shift that runs past midnight), the check-in window, and the job type of a
/// kind of plan found by its link and not by its name.
/// </summary>
public sealed class WorkShiftTests
{
    private static readonly DateOnly Day = new(2026, 11, 30);
    private static readonly Guid Job = Guid.NewGuid();

    private static DateTimeOffset At(string time, int addDays = 0) => new(Day.AddDays(addDays).ToDateTime(TimeOnly.Parse(time)), TimeSpan.FromHours(7));

    private static WorkShift Morning(int breakMinutes = 30) => new()
    {
        Name = "Sáng", Start = new TimeOnly(6, 0), End = new TimeOnly(12, 0), BreakMinutes = breakMinutes, CheckInFrom = new TimeOnly(5, 0), CheckInTo = new TimeOnly(7, 0),
    };

    private static WorkShift Night() => new()
    {
        Name = "Đêm", Start = new TimeOnly(22, 0), End = new TimeOnly(6, 0), BreakMinutes = 60, CheckInFrom = new TimeOnly(21, 0), CheckInTo = new TimeOnly(23, 0),
    };

    private static WorkAssignment OnPlan(WorkShift? shift)
    {
        var plan = new WorkDayPlan { WorkShift = shift, WorkShiftId = shift?.Id };
        return new WorkAssignment { JobTypeId = Job, Date = Day, WorkDayPlan = plan, WorkDayPlanId = plan.Id };
    }

    private static AttendanceSettingsVersion Settings(HoursCountedMode mode) => new()
    {
        EffectiveFrom = new DateOnly(2026, 1, 1), HoursCounted = mode, BreakStart = new TimeOnly(11, 30), BreakEnd = new TimeOnly(12, 30),
    };

    private static int Minutes(DayHours hours) => hours.Jobs.Sum(j => j.Minutes);

    // ---- Hours ----

    [Fact]
    public void The_break_of_the_shift_is_taken_off_and_the_example_of_the_setup_screen_gives_one_and_a_half_cong()
    {
        var settings = Settings(HoursCountedMode.Actual);

        // In 05:30, out 11:10 with a break of 30 minutes: 5 h 10.
        var hours = WorkHoursCalculator.Calculate(At("05:30"), At("11:10"), [OnPlan(Morning(30))], settings);

        Assert.Equal(310, Minutes(hours));
        Assert.Equal(1.5m, AttendanceSettingsVersion.ShiftsOf(settings, Minutes(hours)));
    }

    [Fact]
    public void A_plan_with_a_shift_uses_the_break_of_the_shift_and_not_the_break_window_of_the_settings()
    {
        // The settings break 11:30-12:30 is in the way of this day; a shift of 15 minutes of break counts only those.
        var hours = WorkHoursCalculator.Calculate(At("07:00"), At("13:00"), [OnPlan(Morning(15))], Settings(HoursCountedMode.Actual));

        Assert.Equal(345, Minutes(hours));
    }

    [Fact]
    public void A_plan_without_a_shift_keeps_the_break_window_of_the_settings()
    {
        var hours = WorkHoursCalculator.Calculate(At("07:00"), At("13:00"), [OnPlan(null)], Settings(HoursCountedMode.Actual));

        Assert.Equal(300, Minutes(hours));
    }

    [Fact]
    public void The_break_of_a_shift_is_taken_once_across_the_periods_of_the_plan()
    {
        var plan = new WorkDayPlan { WorkShift = Morning(30) };
        var other = Guid.NewGuid();
        var first = new WorkAssignment { JobTypeId = Job, Date = Day, WorkDayPlan = plan, WorkDayPlanId = plan.Id };
        var second = new WorkAssignment { JobTypeId = other, Date = Day, WorkDayPlan = plan, WorkDayPlanId = plan.Id, StartsAt = At("09:00") };

        var hours = WorkHoursCalculator.Calculate(At("06:00"), At("12:00"), [first, second], Settings(HoursCountedMode.Actual));

        Assert.Equal(360 - 30, Minutes(hours));
    }

    [Fact]
    public void Counting_the_hours_inside_the_shift_cuts_the_time_before_the_start_and_after_the_end()
    {
        var settings = Settings(HoursCountedMode.InsideShift);

        // In 05:30 and out 12:40 on a shift of 06:00-12:00: 6 h inside, less the break of 30 minutes.
        var hours = WorkHoursCalculator.Calculate(At("05:30"), At("12:40"), [OnPlan(Morning(30))], settings);

        Assert.Equal(330, Minutes(hours));
        Assert.Equal((At("06:00"), At("12:00")), (hours.Periods[0].StartsAt, hours.Periods[0].EndsAt));
    }

    [Fact]
    public void Counting_the_actual_hours_keeps_the_time_outside_the_shift()
    {
        var hours = WorkHoursCalculator.Calculate(At("05:30"), At("12:40"), [OnPlan(Morning(30))], Settings(HoursCountedMode.Actual));

        // 7 h 10 less the 30 minute break of the shift.
        Assert.Equal(400, Minutes(hours));
    }

    [Fact]
    public void Counting_inside_the_shift_applies_only_to_a_plan_that_has_one()
    {
        var hours = WorkHoursCalculator.Calculate(At("05:30"), At("12:40"), [OnPlan(null)], Settings(HoursCountedMode.InsideShift));

        // 7 h 10 less the 60 minute break window of the settings.
        Assert.Equal(430 - 60, Minutes(hours));
    }

    [Fact]
    public void Someone_who_checks_in_after_the_shift_has_ended_counts_nothing_inside_it()
    {
        var hours = WorkHoursCalculator.Calculate(At("12:30"), At("14:00"), [OnPlan(Morning())], Settings(HoursCountedMode.InsideShift));

        Assert.Equal(0, Minutes(hours));
    }

    [Fact]
    public void A_shift_that_runs_past_midnight_counts_its_hours_across_the_two_days()
    {
        var settings = Settings(HoursCountedMode.InsideShift);

        // In 21:40 and out 06:20 the next day on a shift of 22:00-06:00: 8 h inside, less the break of an hour.
        var hours = WorkHoursCalculator.Calculate(At("21:40"), At("06:20", addDays: 1), [OnPlan(Night())], settings);

        Assert.Equal(480 - 60, Minutes(hours));
        Assert.Equal(At("06:00", addDays: 1), hours.Periods[0].EndsAt);
    }

    [Fact]
    public void An_overnight_shift_has_the_length_across_midnight()
    {
        Assert.Equal(480, Night().DurationMinutes);
        Assert.True(Night().EndsNextDay);
        Assert.Equal(360, Morning().DurationMinutes);
        Assert.False(Morning().EndsNextDay);
    }

    [Fact]
    public void The_start_and_end_of_a_plan_come_from_its_shift_with_the_end_on_the_next_day_when_it_runs_overnight()
    {
        var night = Night();

        Assert.Equal(At("22:00"), WorkShiftRules.StartOf(night, Day));
        Assert.Equal(At("06:00", addDays: 1), WorkShiftRules.EndOf(night, Day));
        Assert.Null(WorkShiftRules.StartOf(null, Day));
        Assert.Null(WorkShiftRules.EndOf(null, Day));
    }

    // ---- Check-in window ----

    [Theory]
    [InlineData("04:59", false)]
    [InlineData("05:00", true)]
    [InlineData("06:30", true)]
    [InlineData("07:00", true)]
    [InlineData("07:01", false)]
    public void The_check_in_window_of_a_day_shift_holds_its_two_ends(string time, bool inside) =>
        Assert.Equal(inside, Morning().AllowsCheckInAt(TimeOnly.Parse(time)));

    [Theory]
    [InlineData("20:59", false)]
    [InlineData("21:00", true)]
    [InlineData("23:00", true)]
    [InlineData("23:01", false)]
    public void The_check_in_window_of_a_night_shift_before_midnight(string time, bool inside) =>
        Assert.Equal(inside, Night().AllowsCheckInAt(TimeOnly.Parse(time)));

    [Theory]
    [InlineData("22:00", "02:00", "23:30", true)]
    [InlineData("22:00", "02:00", "01:59", true)]
    [InlineData("22:00", "02:00", "02:01", false)]
    [InlineData("22:00", "02:00", "12:00", false)]
    public void A_check_in_window_may_run_past_midnight(string from, string to, string time, bool inside)
    {
        var shift = new WorkShift { CheckInFrom = TimeOnly.Parse(from), CheckInTo = TimeOnly.Parse(to) };

        Assert.Equal(inside, shift.AllowsCheckInAt(TimeOnly.Parse(time)));
    }

    [Fact]
    public void A_check_in_by_the_plan_code_outside_the_window_is_refused_with_its_reason()
    {
        var plan = new WorkDayPlan { Code = "KNL000001", WorkShift = Morning() };

        var refused = WorkShiftRules.CheckInRefusal(plan, At("08:00"));

        Assert.Equal(ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(WorkShiftRules.OutsideCheckInWindow, refused.Details!["reasonCode"]);
        Assert.Contains("05:00", refused.Message.Text);
        Assert.Contains("07:00", refused.Message.Text);
    }

    [Fact]
    public void A_check_in_inside_the_window_or_on_a_plan_without_a_shift_is_never_refused()
    {
        Assert.Null(WorkShiftRules.CheckInRefusal(new WorkDayPlan { WorkShift = Morning() }, At("06:10")));
        Assert.Null(WorkShiftRules.CheckInRefusal(new WorkDayPlan(), At("03:00")));
    }

    [Fact]
    public void The_window_is_read_in_the_business_time_whatever_the_offset_of_the_clock()
    {
        var plan = new WorkDayPlan { WorkShift = Morning() };

        // 23:30Z the day before is 06:30 in Vietnam.
        Assert.Null(WorkShiftRules.CheckInRefusal(plan, new DateTimeOffset(2026, 11, 29, 23, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void A_shift_with_no_zone_applies_everywhere_and_one_with_zones_only_there()
    {
        var zone = Guid.NewGuid();
        var shift = Morning();

        Assert.True(shift.AppliesTo(zone));

        shift.Zones.Add(new WorkShiftZone { ZoneId = zone });

        Assert.True(shift.AppliesTo(zone));
        Assert.False(shift.AppliesTo(Guid.NewGuid()));
    }

    // ---- The job type of a plan kind ----

    [Theory]
    [InlineData("Thu hoạch", WorkDayPlanKind.Harvest)]
    [InlineData("THU HOẠCH", WorkDayPlanKind.Harvest)]
    [InlineData("Ươm", WorkDayPlanKind.Nursery)]
    [InlineData("ươm", WorkDayPlanKind.Nursery)]
    [InlineData(" Treo giống ", WorkDayPlanKind.Seeding)]
    [InlineData("treo giống", WorkDayPlanKind.Seeding)]
    public void The_job_types_made_before_the_link_get_their_kind_from_the_name_they_were_found_by(string name, WorkDayPlanKind kind) =>
        Assert.Equal(kind, JobTypePlanKindBackfill.KindOf(name));

    [Theory]
    [InlineData("Thu hoach")]
    [InlineData("Thu hoạch hàu")]
    [InlineData("Vệ sinh dây giàn")]
    [InlineData("")]
    [InlineData(null)]
    public void Any_other_name_gets_no_kind(string? name) => Assert.Null(JobTypePlanKindBackfill.KindOf(name));

    [Fact]
    public void The_backfill_sets_each_kind_by_name_ignoring_letter_case_and_then_gives_the_plans_the_job_type_of_their_kind()
    {
        var statements = JobTypePlanKindBackfill.Statements();

        Assert.Equal(4, statements.Count);
        Assert.Contains(statements, s => s.Contains("PlanKind = 'Harvest'") && s.Contains("N'Thu hoạch'") && s.Contains("CI_AS"));
        Assert.Contains(statements, s => s.Contains("PlanKind = 'Nursery'") && s.Contains("N'Ươm'"));
        Assert.Contains(statements, s => s.Contains("PlanKind = 'Seeding'") && s.Contains("N'Treo giống'"));
        // Only a job type that has no kind yet is touched, so a rerun changes nothing.
        Assert.All(statements.Take(3), s => Assert.Contains("PlanKind IS NULL", s));
        // The plan of a purchase request keeps no job type: that is what tells it from the older staffing plan of a request.
        Assert.Contains("PurchaseRequestId IS NULL", statements[3]);
        Assert.Contains("p.Kind <> 'Other'", statements[3]);
    }

    private static PlanOutsiderHire Hire(WorkDayPlan plan) => new() { Plan = plan, People = 2, RatePerSession = 150_000 };

    [Fact]
    public void The_outsiders_of_a_plan_cost_at_the_job_type_the_plan_stores_whatever_it_is_named_now()
    {
        var stored = new JobType { Name = "Gặt hàu", PlanKind = WorkDayPlanKind.Harvest, StatusId = StatusIds.Usage.InUse };
        var plan = new WorkDayPlan { Kind = WorkDayPlanKind.Harvest, JobTypeId = stored.Id, JobType = stored };

        var pieces = LaborCostCalculator.OutsiderPieces([Hire(plan)], new Dictionary<Guid, JobType> { [stored.Id] = stored });

        Assert.Equal(stored.Id, Assert.Single(pieces).JobTypeId);
    }

    [Fact]
    public void A_plan_that_stores_no_job_type_costs_at_the_job_type_in_use_that_holds_its_kind()
    {
        var holder = new JobType { Name = "Treo", PlanKind = WorkDayPlanKind.Seeding, StatusId = StatusIds.Usage.InUse };
        var old = new JobType { Name = "Thả cũ", PlanKind = WorkDayPlanKind.Seeding, StatusId = StatusIds.Usage.Discontinued };
        var other = new JobType { Name = "Treo giống", StatusId = StatusIds.Usage.InUse };
        var plan = new WorkDayPlan { Kind = WorkDayPlanKind.Seeding };

        var pieces = LaborCostCalculator.OutsiderPieces(
            [Hire(plan)], new Dictionary<Guid, JobType> { [old.Id] = old, [other.Id] = other, [holder.Id] = holder });

        Assert.Equal(holder.Id, Assert.Single(pieces).JobTypeId);
    }

    [Fact]
    public void A_plan_of_another_job_costs_at_its_own_job_type()
    {
        var own = new JobType { Name = "Vệ sinh", StatusId = StatusIds.Usage.InUse };
        var plan = new WorkDayPlan { Kind = WorkDayPlanKind.Other, JobTypeId = own.Id };

        var pieces = LaborCostCalculator.OutsiderPieces([Hire(plan)], new Dictionary<Guid, JobType> { [own.Id] = own });

        Assert.Equal(own.Id, Assert.Single(pieces).JobTypeId);
    }
}
