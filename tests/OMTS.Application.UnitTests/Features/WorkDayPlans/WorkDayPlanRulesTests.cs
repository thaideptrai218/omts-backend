using OMTS.Application.Features.Harvest.Plans;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>The status of a work-day plan against its people, the answer of an invited employee, the expiry of invitations and the plan of a harvest line.</summary>
public sealed class WorkDayPlanRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(7));

    private static WorkDayPlan Plan(int required, WorkDayPlanStatus status = WorkDayPlanStatus.Staffing) => new() { Code = "KNL000001", RequiredPeople = required, Status = status };

    private static WorkDayPlanMember Member(WorkDayPlan plan, WorkDayMemberState state, DateTimeOffset? deadline = null)
    {
        var member = new WorkDayPlanMember { Plan = plan, State = state, Deadline = deadline, Employee = new() { FullName = "Lan" } };
        plan.Members.Add(member);
        return member;
    }

    [Fact]
    public void A_plan_is_ready_when_confirmed_members_and_outsiders_reach_the_people_needed()
    {
        var plan = Plan(5);
        Member(plan, WorkDayMemberState.Accepted);
        Member(plan, WorkDayMemberState.ConfirmedOnBehalf);
        Member(plan, WorkDayMemberState.Invited);
        Member(plan, WorkDayMemberState.Declined);
        plan.OutsiderHires.Add(new PlanOutsiderHire { People = 2 });

        Assert.Equal(4, WorkDayPlanRules.Present(plan));
        Assert.Equal(WorkDayPlanStatus.Staffing, WorkDayPlanRules.Settle(plan, Now).To);
        Assert.Equal(1, WorkDayPlanRules.Missing(plan));

        plan.OutsiderHires.Add(new PlanOutsiderHire { People = 1 });
        var settlement = WorkDayPlanRules.Settle(plan, Now);

        Assert.True(settlement.BecameReady);
        Assert.Equal(WorkDayPlanStatus.Ready, plan.Status);
        Assert.Equal(0, WorkDayPlanRules.Missing(plan));
    }

    [Fact]
    public void A_plan_that_becomes_full_ends_the_invitations_still_waiting()
    {
        var plan = Plan(2);
        Member(plan, WorkDayMemberState.ConfirmedOnBehalf);
        Member(plan, WorkDayMemberState.Accepted);
        var waiting = Member(plan, WorkDayMemberState.Invited);
        var declined = Member(plan, WorkDayMemberState.Declined);

        var settlement = WorkDayPlanRules.Settle(plan, Now);

        Assert.Equal([waiting], settlement.Unsuccessful);
        Assert.Equal(WorkDayMemberState.Unsuccessful, waiting.State);
        Assert.Equal(Now, waiting.RespondedAt);
        Assert.Equal(WorkDayMemberState.Declined, declined.State);
    }

    [Fact]
    public void Raising_the_number_or_a_removal_makes_a_ready_plan_short_again_but_not_one_that_is_running()
    {
        var plan = Plan(1);
        var member = Member(plan, WorkDayMemberState.ConfirmedOnBehalf);
        WorkDayPlanRules.Settle(plan, Now);
        Assert.Equal(WorkDayPlanStatus.Ready, plan.Status);

        plan.RequiredPeople = 3;
        Assert.True(WorkDayPlanRules.Settle(plan, Now).BecameShort);
        Assert.Equal(WorkDayPlanStatus.Staffing, plan.Status);

        plan.RequiredPeople = 1;
        WorkDayPlanRules.Settle(plan, Now);
        plan.Members.Remove(member);
        Assert.Equal(WorkDayPlanStatus.Staffing, WorkDayPlanRules.Settle(plan, Now).To);

        var running = Plan(2, WorkDayPlanStatus.InProgress);
        Member(running, WorkDayMemberState.ConfirmedOnBehalf);
        Assert.Equal(WorkDayPlanStatus.InProgress, WorkDayPlanRules.Settle(running, Now).To);
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Completed)]
    [InlineData(WorkDayPlanStatus.Cancelled)]
    public void A_plan_that_is_over_is_not_settled(WorkDayPlanStatus status)
    {
        var plan = Plan(1, status);
        Member(plan, WorkDayMemberState.Accepted);

        Assert.Equal(status, WorkDayPlanRules.Settle(plan, Now).To);
        Assert.Equal(status, plan.Status);
    }

    [Fact]
    public void An_answer_in_time_is_taken_and_a_late_one_is_unsuccessful()
    {
        var plan = Plan(3);
        var inTime = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(10));
        var declines = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(10));
        var late = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(-1));

        Assert.Equal(WorkDayAnswer.Taken, WorkDayPlanRules.Answer(plan, inTime, true, null, Now));
        Assert.Equal(WorkDayMemberState.Accepted, inTime.State);
        Assert.Equal(WorkDayAnswer.Taken, WorkDayPlanRules.Answer(plan, declines, false, "Bận", Now));
        Assert.Equal((WorkDayMemberState.Declined, "Bận"), (declines.State, declines.Reason));
        Assert.Equal(WorkDayAnswer.TooLate, WorkDayPlanRules.Answer(plan, late, true, null, Now));
        Assert.Equal(WorkDayMemberState.Unsuccessful, late.State);
        Assert.Equal(WorkDayAnswer.NotPending, WorkDayPlanRules.Answer(plan, late, true, null, Now));
    }

    [Fact]
    public void An_accept_after_the_plan_became_full_is_unsuccessful()
    {
        var plan = Plan(1, WorkDayPlanStatus.Ready);
        Member(plan, WorkDayMemberState.ConfirmedOnBehalf);
        var accepting = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(10));

        Assert.Equal(WorkDayAnswer.TooLate, WorkDayPlanRules.Answer(plan, accepting, true, null, Now));
        Assert.Equal(WorkDayMemberState.Unsuccessful, accepting.State);
        Assert.Equal(1, WorkDayPlanRules.Present(plan));
    }

    [Fact]
    public void Invitations_past_their_deadline_expire_and_the_others_wait()
    {
        var plan = Plan(2);
        var overdue = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(-1));
        var waiting = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(5));
        var confirmed = Member(plan, WorkDayMemberState.Accepted, Now.AddMinutes(-30));

        Assert.Equal([overdue], WorkDayPlanRules.ExpireOverdue(plan, Now));
        Assert.Equal(WorkDayMemberState.Expired, overdue.State);
        Assert.Equal(WorkDayMemberState.Invited, waiting.State);
        Assert.Equal(WorkDayMemberState.Accepted, confirmed.State);
        Assert.Empty(WorkDayPlanRules.ExpireOverdue(plan, Now));
    }

    [Fact]
    public void The_plan_of_a_harvest_line_is_completed_with_the_line_and_open_again_when_the_line_is()
    {
        var plan = Plan(1, WorkDayPlanStatus.Ready);
        Member(plan, WorkDayMemberState.Accepted);

        Assert.False(WorkDayPlanRules.FollowHarvestLine(plan, lineDone: false, Now));
        Assert.True(WorkDayPlanRules.FollowHarvestLine(plan, lineDone: true, Now));
        Assert.Equal((WorkDayPlanStatus.Completed, Now), (plan.Status, plan.CompletedAt));

        Assert.True(WorkDayPlanRules.FollowHarvestLine(plan, lineDone: false, Now));
        Assert.Equal(WorkDayPlanStatus.Ready, plan.Status);
        Assert.Null(plan.CompletedAt);
    }

    [Fact]
    public void A_harvest_plan_cannot_be_handed_out_until_the_plan_of_each_line_is_locked_and_the_answer_lists_the_ones_not()
    {
        var raftA = new OMTS.Domain.Entities.Farming.Raft { Code = "B01" };
        var raftB = new OMTS.Domain.Entities.Farming.Raft { Code = "B02" };
        var locked = Plan(1, WorkDayPlanStatus.Locked);
        var open = Plan(4);
        Member(open, WorkDayMemberState.Accepted);
        var harvest = new HarvestPlan
        {
            Code = "KHT000007",
            Lines = [new HarvestPlanLine { LineNumber = 1, Raft = raftA, WorkDayPlan = locked }, new HarvestPlanLine { LineNumber = 2, Raft = raftB, WorkDayPlan = open }],
        };

        var refused = WorkDayPlanHarvestLink.GateAssign(harvest);

        Assert.NotNull(refused);
        Assert.Equal(OMTS.Application.Common.Results.ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, refused.Details!["reasonCode"]);
        Assert.Contains("B02", refused.Message.Text);
        Assert.DoesNotContain("B01", refused.Message.Text);
        var listed = Assert.IsType<List<ShortWorkDayPlan>>(refused.Details["plans"]);
        Assert.Equal([new ShortWorkDayPlan(open.Id, "KNL000001", "B02", 4, 1)], listed);

        // Locking is enough, short of people or not; a plan that is running or done is past the gate.
        open.Status = WorkDayPlanStatus.Locked;
        Assert.Null(WorkDayPlanHarvestLink.GateAssign(harvest));
        Assert.Equal(["Bè B01 (KNL000001) còn thiếu 1 người.", "Bè B02 (KNL000001) còn thiếu 3 người."], WorkDayPlanHarvestLink.ShortWarnings(harvest));
        open.Status = WorkDayPlanStatus.InProgress;
        Assert.Null(WorkDayPlanHarvestLink.GateAssign(harvest));
    }

    [Theory]
    [InlineData(WorkDayPlanKind.Harvest)]
    [InlineData(WorkDayPlanKind.Nursery)]
    [InlineData(WorkDayPlanKind.Seeding)]
    public void A_job_type_that_holds_a_plan_kind_is_field_work_whatever_its_name(WorkDayPlanKind kind)
    {
        var renamed = new JobType { Name = "Tên mới", PlanKind = kind };

        Assert.True(WorkDayPlanRules.IsFieldJob(renamed));
        Assert.False(WorkDayPlanRules.UsableForOther(renamed));
    }

    [Fact]
    public void A_job_type_with_no_plan_kind_is_not_field_work_even_when_it_is_named_like_one()
    {
        var named = new JobType { Name = "Thu hoạch" };

        Assert.False(WorkDayPlanRules.IsFieldJob(named));
        Assert.True(WorkDayPlanRules.UsableForOther(named));
        Assert.False(WorkDayPlanRules.IsFieldJob(null));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void The_people_needed_are_one_to_five_hundred(int people, bool valid) => Assert.Equal(valid, WorkDayPlanRules.ValidRequiredPeople(people));

    [Fact]
    public void The_people_needed_are_required()
    {
        Assert.False(WorkDayPlanRules.ValidRequiredPeople(null));
    }

    // ---- The lock of the team, overlapping times and the answer of a person who declined ----

    private static DateTimeOffset Time(int hour, int day = 28) => new(2026, 11, day, hour, 0, 0, TimeSpan.FromHours(7));

    private static WorkDayPlan Timed(int from, int? to, int day = 28) => new()
    {
        Code = "KNL000001", WorkDate = new DateOnly(2026, 11, day), StartsAt = Time(from, day), ExpectedEndAt = to is { } end ? Time(end, day) : null,
    };

    [Fact]
    public void Plans_overlap_only_when_both_have_times_that_cross_and_a_plan_without_a_start_overlaps_its_whole_day()
    {
        Assert.True(WorkDayPlanRules.Overlaps(Timed(8, 12), Timed(10, 14)));
        Assert.True(WorkDayPlanRules.Overlaps(Timed(10, 14), Timed(8, 12)));
        Assert.True(WorkDayPlanRules.Overlaps(Timed(8, 17), Timed(10, 12)));
        // Touching is not crossing: one ends when the other starts.
        Assert.False(WorkDayPlanRules.Overlaps(Timed(6, 10), Timed(10, 14)));
        Assert.False(WorkDayPlanRules.Overlaps(Timed(6, 10), Timed(14, 17)));
        // Another day never overlaps.
        Assert.False(WorkDayPlanRules.Overlaps(Timed(8, 12), Timed(8, 12, day: 29)));
        // No start time: nothing says they are apart. No end: it runs to the end of the day.
        Assert.True(WorkDayPlanRules.Overlaps(new WorkDayPlan { WorkDate = new DateOnly(2026, 11, 28) }, Timed(14, 17)));
        Assert.True(WorkDayPlanRules.Overlaps(Timed(6, null), Timed(14, 17)));
        Assert.False(WorkDayPlanRules.Overlaps(Timed(14, 17), Timed(6, 10)));
    }

    [Fact]
    public void The_deadline_of_an_invitation_never_passes_the_start_of_the_plan()
    {
        var plan = Timed(10, 12);

        Assert.Equal(Time(10), WorkDayPlanRules.EffectiveDeadline(plan, Time(11)));
        Assert.Equal(Time(9), WorkDayPlanRules.EffectiveDeadline(plan, Time(9)));
        Assert.Equal(Time(11), WorkDayPlanRules.EffectiveDeadline(new WorkDayPlan(), Time(11)));
    }

    [Fact]
    public void Locking_ends_the_waiting_invitations_whatever_the_people_and_opening_again_follows_the_people()
    {
        var plan = Plan(3, WorkDayPlanStatus.Staffing);
        Member(plan, WorkDayMemberState.Accepted);
        var waiting = Member(plan, WorkDayMemberState.Invited);
        var declined = Member(plan, WorkDayMemberState.Declined);

        var ended = WorkDayPlanRules.Lock(plan, Now);

        Assert.Equal([waiting], ended);
        Assert.Equal((WorkDayPlanStatus.Locked, WorkDayMemberState.Unsuccessful, WorkDayMemberState.Declined), (plan.Status, waiting.State, declined.State));
        Assert.True(WorkDayPlanRules.Open(plan.Status));
        Assert.True(WorkDayPlanRules.IsShort(plan));
        Assert.Equal("Thiếu 2 người", WorkDayPlanRules.ShortWarning(plan));
        Assert.Equal(WorkDayPlanStatus.Locked, WorkDayPlanRules.Settle(plan, Now).To);

        WorkDayPlanRules.Unlock(plan);
        Assert.Equal(WorkDayPlanStatus.Staffing, plan.Status);
        plan.RequiredPeople = 1;
        plan.Status = WorkDayPlanStatus.Locked;
        WorkDayPlanRules.Unlock(plan);
        Assert.Equal(WorkDayPlanStatus.Ready, plan.Status);
        Assert.Null(WorkDayPlanRules.ShortWarning(plan));
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing, false, false)]
    [InlineData(WorkDayPlanStatus.Ready, false, true)]
    [InlineData(WorkDayPlanStatus.Locked, true, true)]
    [InlineData(WorkDayPlanStatus.InProgress, true, true)]
    [InlineData(WorkDayPlanStatus.Completed, false, true)]
    public void The_attendance_code_and_the_hand_out_need_a_locked_or_running_plan(WorkDayPlanStatus status, bool lockedOrRunning, bool staffed)
    {
        Assert.Equal(lockedOrRunning, WorkDayPlanRules.IsLockedOrRunning(status));
        Assert.Equal(lockedOrRunning, WorkDayPlanAccess.TakesAttendance(status));
        Assert.Equal(staffed, WorkDayPlanRules.IsStaffed(status));
        Assert.Equal(status is WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready, WorkDayPlanRules.CanLock(status));
        Assert.Equal(status is WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready or WorkDayPlanStatus.InProgress, WorkDayPlanRules.AcceptsPeople(status));
    }

    [Fact]
    public void A_person_who_declined_accepts_until_the_deadline_while_the_plan_has_room_and_not_after()
    {
        var plan = Plan(3);
        var member = Member(plan, WorkDayMemberState.Declined, Now.AddMinutes(10));
        member.Reason = "Bận";

        Assert.True(WorkDayPlanRules.CanAnswer(plan, member, Now));
        Assert.Equal(WorkDayAnswer.Taken, WorkDayPlanRules.Answer(plan, member, true, null, Now));
        Assert.Equal((WorkDayMemberState.Accepted, (string?)null), (member.State, member.Reason));

        var late = Member(plan, WorkDayMemberState.Declined, Now.AddMinutes(-1));
        Assert.Equal(WorkDayAnswer.TooLate, WorkDayPlanRules.Answer(plan, late, true, null, Now));
        Assert.Equal(WorkDayMemberState.Unsuccessful, late.State);

        var expired = Member(plan, WorkDayMemberState.Expired, Now.AddMinutes(-10));
        Assert.Equal(WorkDayAnswer.TooLate, WorkDayPlanRules.Answer(plan, expired, true, null, Now));
        Assert.Equal(WorkDayMemberState.Unsuccessful, expired.State);
    }

    [Fact]
    public void Nothing_is_taken_after_the_plan_is_locked_and_a_no_to_a_declined_place_changes_nothing()
    {
        var plan = Plan(3, WorkDayPlanStatus.Locked);
        var invited = Member(plan, WorkDayMemberState.Invited, Now.AddMinutes(10));
        var declined = Member(plan, WorkDayMemberState.Declined, Now.AddMinutes(10));

        Assert.False(WorkDayPlanRules.CanAnswer(plan, invited, Now));
        Assert.Equal(WorkDayAnswer.NotPending, WorkDayPlanRules.Answer(plan, declined, false, null, Now));
        Assert.Equal(WorkDayMemberState.Declined, declined.State);
        Assert.Equal(WorkDayAnswer.TooLate, WorkDayPlanRules.Answer(plan, invited, true, null, Now));
    }
}
