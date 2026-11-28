using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>The row of the workforce board says which plan the current job period belongs to, so the board does not guess.</summary>
public sealed class AssignmentViewPlanTests
{
    private static readonly DateOnly Day = new(2026, 11, 30);
    private static readonly FarmingZone Zone = new() { Code = "KV01" };
    private static readonly Employee Lan = new() { Code = "NV001", FullName = "Lan" };

    private static WorkAssignment Period(string job, WorkDayPlan? plan, DateTimeOffset? startsAt) => new()
    {
        Employee = Lan, EmployeeId = Lan.Id, Zone = Zone, ZoneId = Zone.Id, JobType = new JobType { Name = job }, Date = Day,
        StartsAt = startsAt, WorkDayPlan = plan, WorkDayPlanId = plan?.Id,
    };

    private static AssignmentView Row(params WorkAssignment[] periods) =>
        Assert.Single(WorkRules.Rows(periods, new Dictionary<Guid, Attendance>(), new HashSet<Guid>()));

    [Fact]
    public void An_assignment_on_a_plan_carries_the_plan_id_and_code()
    {
        var plan = new WorkDayPlan { Code = "KNL000007" };

        var row = Row(Period(RecordCrewJobs.Seeding, plan, null));

        Assert.Equal(plan.Id, row.WorkDayPlanId);
        Assert.Equal("KNL000007", row.PlanCode);
    }

    [Fact]
    public void An_assignment_on_its_own_has_neither()
    {
        var row = Row(Period("Vệ sinh", null, null));

        Assert.Null(row.WorkDayPlanId);
        Assert.Null(row.PlanCode);
    }

    [Fact]
    public void The_plan_is_the_one_of_the_latest_job_period_of_the_day()
    {
        var plan = new WorkDayPlan { Code = "KNL000007" };
        var first = Period(RecordCrewJobs.Seeding, plan, null);
        var later = Period("Vệ sinh", null, new DateTimeOffset(2026, 11, 30, 13, 0, 0, TimeSpan.FromHours(7)));

        var row = Row(first, later);

        Assert.Null(row.WorkDayPlanId);
        Assert.Null(row.PlanCode);
    }
}
