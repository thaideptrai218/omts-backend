using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>One person on two work-day plans of one day: each plan is paid for the time worked on it, whatever the planned order was.</summary>
public sealed class TwoPlansInADayTests
{
    private static readonly Guid Job = Guid.NewGuid();
    private static readonly WorkDayPlan A = PlanAt(7, 11);
    private static readonly WorkDayPlan B = PlanAt(13, 17);

    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 12, 18, hour, minute, 0, TimeSpan.FromHours(7));

    private static WorkDayPlan PlanAt(int from, int to) => new() { Code = $"KNL{from}", WorkDate = new DateOnly(2026, 12, 18), StartsAt = At(from), ExpectedEndAt = At(to) };

    private static WorkAssignment Row(WorkDayPlan plan, DateTimeOffset? startsAt) => new() { JobTypeId = Job, WorkDayPlanId = plan.Id, WorkDayPlan = plan, StartsAt = startsAt };

    private static int MinutesOn(WorkDayPlan plan, Attendance record, IEnumerable<WorkAssignment> periods) =>
        WorkHoursCalculator.Calculate(record, periods, null).Periods.Where(p => p.WorkDayPlanId == plan.Id).Sum(p => p.Minutes);

    [Fact]
    public void A_plan_the_person_never_started_takes_no_time_from_the_plan_they_worked_on()
    {
        WorkAssignment[] periods = [Row(A, null), Row(B, At(13))];
        var record = new Attendance { CheckInAt = At(7), CheckOutAt = At(15), SessionPlanId = A.Id };

        Assert.Equal((480, 0), (MinutesOn(A, record, periods), MinutesOn(B, record, periods)));
        Assert.Equal((null, null), WorkPeriods.TimesOf(B.Id, record, periods));
        Assert.Equal((At(7), At(15)), WorkPeriods.TimesOf(A.Id, record, periods));
    }

    [Fact]
    public void Working_the_later_plan_first_pays_both_sessions_and_not_the_time_between()
    {
        var (first, second) = (Row(A, null), Row(B, At(13)));
        WorkAssignment[] periods = [first, second];
        var record = new Attendance();
        WorkPeriods.Start(second, At(6), record, periods);
        (record.CheckInAt, record.SessionPlanId, record.CheckOutAt) = (At(6), B.Id, At(9));

        second.EndsAt = record.CheckOutAt;
        WorkPeriods.Start(first, At(10), record, periods);
        (record.SessionPlanId, record.CheckOutAt) = (A.Id, At(12));

        Assert.Equal((120, 180), (MinutesOn(A, record, periods), MinutesOn(B, record, periods)));
        Assert.Equal((At(6), At(9)), WorkPeriods.TimesOf(B.Id, record, periods));
        Assert.Equal((At(10), At(12)), WorkPeriods.TimesOf(A.Id, record, periods));
    }

    [Fact]
    public void A_completed_plan_does_not_hold_its_people_from_another_plan_of_the_same_hours()
    {
        var done = PlanAt(7, 11);
        var other = PlanAt(8, 10);
        Assert.True(WorkDayPlanRules.Overlaps(done, other));

        done.Status = WorkDayPlanStatus.Completed;

        Assert.False(WorkDayPlanRules.Overlaps(done, other));
    }
}
