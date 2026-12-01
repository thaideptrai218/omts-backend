using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest.Plans;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// A plan that changes under the people on it (answers, confirmations, removals, a new time or day, a harvest line that moves, a cancel) in one transaction: the first assignment of a person's day is handed from one
/// plan to another in two saves, and nothing of the first may stay when the second fails. Also the work order of a locked plan and the locks of an employee-day.
/// </summary>
public sealed partial class WorkDayPlanStaffingServiceTests
{
    /// <summary>Lan is accepted on the plan of the fixture (14:00-17:00, tomorrow) and on another plan; <paramref name="otherFirst"/> says which of the two holds his first assignment of the day.</summary>
    private (WorkAssignment Mine, WorkAssignment Other, WorkDayPlan OtherPlan, WorkDayPlanMember Member) LanOnTwoPlans(Fixture f, int otherFrom, int otherTo, bool otherFirst)
    {
        f.Plan.StartsAt = At(14);
        f.Plan.ExpectedEndAt = At(17);
        var otherPlan = OtherPlan(f, "KNL000002", At(otherFrom), At(otherTo));
        var member = f.Invited(f.Lan);
        member.State = WorkDayMemberState.Accepted;
        var mine = new WorkAssignment { EmployeeId = f.Lan.Id, Date = Tomorrow, RaftId = f.Raft.Id, ZoneId = f.Zone.Id, JobTypeId = f.Job.Id, WorkDayPlanId = f.Plan.Id, StartsAt = otherFirst ? f.Plan.StartsAt : null };
        f.Store.Add(mine);
        mine.WorkDayPlan = f.Plan;
        member.WorkAssignmentId = mine.Id;
        var other = OnOtherPlan(f, f.Lan, otherPlan, otherFirst ? null : otherPlan.StartsAt);
        return (mine, other, otherPlan, member);
    }

    // ---- One transaction ----

    [Fact]
    public async Task When_the_second_save_of_a_swap_fails_nothing_of_the_first_stays_and_the_retry_places_the_person_once()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(5);
        f.Plan.ExpectedEndAt = At(8);
        var lan = f.Invited(f.Lan);
        var later = OtherPlan(f, "KNL000002", At(14), At(17));
        var first = OnOtherPlan(f, f.Lan, later);
        // The first save (the old first assignment gets its start) works, the second (the answer) meets another writer, then everything works.
        f.SaveFailures.Enqueue(null);
        f.SaveFailures.Enqueue(new ConcurrencyConflictException(new InvalidOperationException()));
        var seenAtDiscard = new List<(DateTimeOffset? Start, int Rows, WorkDayMemberState State)>();
        f.OnDiscard = () => seenAtDiscard.Add((first.StartsAt, f.Store.Rows.Count, lan.State));

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        // At the moment the failed attempt was forgotten the rollback had given the first assignment its old (no) start and removed the new row, and the member was still Invited.
        Assert.Equal([((DateTimeOffset?)null, 1, WorkDayMemberState.Invited)], seenAtDiscard);
        Assert.Equal((1, 1), (f.Rollbacks, f.Commits));
        Assert.Equal(At(14), first.StartsAt);
        Assert.Equal(2, f.Store.Rows.Count);
        Assert.Null(f.Store.Rows.Single(r => r.WorkDayPlanId == f.Plan.Id).StartsAt);
        Assert.Equal(WorkDayMemberState.Accepted, lan.State);
    }

    [Fact]
    public async Task When_every_attempt_fails_the_person_keeps_the_invitation_and_the_old_first_assignment()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(5);
        f.Plan.ExpectedEndAt = At(8);
        var lan = f.Invited(f.Lan);
        var first = OnOtherPlan(f, f.Lan, OtherPlan(f, "KNL000002", At(14), At(17)));
        for (var i = 0; i < 3; i++)
        {
            f.SaveFailures.Enqueue(null);
            f.SaveFailures.Enqueue(new ConcurrencyConflictException(new InvalidOperationException()));
        }

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default));

        Assert.Equal((0, 3), (f.Commits, f.Rollbacks));
        Assert.Null(first.StartsAt);
        Assert.Single(f.Store.Rows);
        Assert.Equal((WorkDayMemberState.Invited, f.Plan.Id, (DateTimeOffset?)Now.AddMinutes(30)), (lan.State, f.Plan.Id, lan.Deadline));
    }

    [Fact]
    public async Task A_person_confirmed_without_an_invitation_joins_the_plan_only_when_the_assignment_is_placed()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(8);
        f.Plan.ExpectedEndAt = At(12);
        OnOtherPlan(f, f.Lan, OtherPlan(f, "KNL000002", At(10), At(14)));

        var refused = await Build(f, Owner()).Staffing.ConfirmEmployeeAsync(f.Plan.Id, new ConfirmWorkDayEmployeeRequest(f.Lan.Id, "Gọi điện"), default);

        Assert.Equal("BUSY_ELSEWHERE", refused.Error!.Details!["reasonCode"]);
        Assert.Empty(f.Plan.Members);
        Assert.Equal(0, f.Commits);
    }

    [Fact]
    public async Task Each_placement_locks_the_person_and_the_day()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(14);
        f.Plan.ExpectedEndAt = At(17);
        f.Invited(f.Lan);

        await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal([$"work-day:{f.Lan.Id:N}:{Tomorrow:yyyyMMdd}"], f.Locks);
    }

    // ---- A plan that changes under the people on it ----

    [Fact]
    public async Task A_new_time_that_meets_another_plan_of_the_person_is_refused_naming_the_people_and_leaves_everything()
    {
        var f = new Fixture(required: 2);
        var (mine, _, _, _) = LanOnTwoPlans(f, 6, 10, otherFirst: true);
        f.Minh.AccountId = Guid.NewGuid();
        var staffing = Build(f, Owner()).Staffing;

        var refused = await staffing.FollowPlaceAsync(f.Plan, Tomorrow, At(8), At(12), f.Zone.Id, f.Raft.Id, default);

        Assert.Equal("BUSY_ELSEWHERE", refused!.Details!["reasonCode"]);
        Assert.Contains("Lan", refused.Message.Text);
        Assert.Contains("KNL000002", refused.Message.Text);
        Assert.Equal((At(14), At(14), At(17)), (mine.StartsAt, f.Plan.StartsAt, f.Plan.ExpectedEndAt));

        var moved = await staffing.FollowPlaceAsync(f.Plan, Tomorrow, At(11), At(13), f.Zone.Id, f.Raft.Id, default);

        Assert.Null(moved);
        Assert.Equal((At(11), At(11), At(13)), (mine.StartsAt, f.Plan.StartsAt, f.Plan.ExpectedEndAt));
    }

    [Fact]
    public async Task A_second_plan_that_moves_to_another_day_takes_its_assignment_along_and_becomes_first_there_and_the_day_it_left_keeps_its_first()
    {
        var f = new Fixture(required: 2);
        var (mine, other, _, _) = LanOnTwoPlans(f, 6, 10, otherFirst: true);
        var nextDay = Tomorrow.AddDays(1);
        var start = At(14).AddDays(1);

        var moved = await Build(f, Owner()).Staffing.FollowPlaceAsync(f.Plan, nextDay, start, start.AddHours(3), f.Zone.Id, f.Raft.Id, default);

        Assert.Null(moved);
        Assert.Equal((nextDay, (DateTimeOffset?)null), (mine.Date, mine.StartsAt));
        Assert.Equal((Tomorrow, (DateTimeOffset?)null), (other.Date, other.StartsAt));
        Assert.Equal(nextDay, f.Plan.WorkDate);
    }

    [Fact]
    public async Task A_plan_that_moves_later_than_the_other_hands_the_first_place_of_the_day_to_the_other()
    {
        var f = new Fixture(required: 2);
        var (mine, other, otherPlan, _) = LanOnTwoPlans(f, 19, 22, otherFirst: false);
        Assert.Null(mine.StartsAt);

        var moved = await Build(f, Owner()).Staffing.FollowPlaceAsync(f.Plan, Tomorrow, At(23), At(23).AddMinutes(30), f.Zone.Id, f.Raft.Id, default);

        Assert.Null(moved);
        Assert.Null(other.StartsAt);
        Assert.Equal(At(23), mine.StartsAt);
        Assert.Equal(otherPlan.Id, other.WorkDayPlanId);
        // The old first assignment got its start in a save of its own before the other one lost it.
        Assert.True(f.Saves >= 2);
    }

    [Fact]
    public async Task A_harvest_line_that_moves_meets_the_other_plans_of_its_people_the_same_way()
    {
        var f = new Fixture(required: 2);
        var (mine, _, _, _) = LanOnTwoPlans(f, 6, 10, otherFirst: true);
        f.Lan.AccountId = Guid.NewGuid();
        var services = Build(f, Owner());
        var line = new HarvestPlanLine { LineNumber = 1, Raft = f.Raft, RaftId = f.Raft.Id, WorkDayPlan = f.Plan };
        var harvest = new HarvestPlan { Code = "KHT000001", Lines = [line] };
        var kept = new Dictionary<Guid, OMTS.Domain.Entities.Farming.Raft> { [line.Id] = f.Raft };

        var refused = await services.Link.FollowAsync(harvest, At(9), Tomorrow, kept, default);
        var moved = await services.Link.FollowAsync(harvest, At(12), Tomorrow, kept, default);

        Assert.Equal("BUSY_ELSEWHERE", refused!.Details!["reasonCode"]);
        Assert.Null(moved);
        Assert.Equal((At(12), At(12)), (mine.StartsAt, f.Plan.StartsAt));
        Assert.Contains(f.NoticeTypes, t => t == NotificationTypes.WorkDayPlanChanged);
    }

    [Fact]
    public async Task Taking_a_person_off_the_plan_that_held_their_first_assignment_promotes_the_next_one_of_the_day()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(6);
        f.Plan.ExpectedEndAt = At(10);
        var (mine, other, _, member) = LanOnTwoPlans(f, 14, 17, otherFirst: false);
        f.Plan.StartsAt = At(6);
        Assert.Equal((null, At(14)), (mine.StartsAt, other.StartsAt));

        var result = await Build(f, Owner()).Staffing.RemoveMemberAsync(f.Plan.Id, member.Id, null, default);

        Assert.True(result.IsSuccess);
        Assert.DoesNotContain(mine, f.Store.Rows);
        Assert.Null(other.StartsAt);
        Assert.Equal(1, f.Commits);
    }

    [Fact]
    public async Task Cancelling_the_plan_that_held_the_first_assignment_promotes_the_next_one_of_the_day()
    {
        var f = new Fixture(required: 2);
        var (mine, other, _, _) = LanOnTwoPlans(f, 19, 22, otherFirst: false);
        Assert.Null(mine.StartsAt);
        f.Lan.AccountId = Guid.NewGuid();

        await Build(f, Owner()).Staffing.ReleaseAssignmentsAsync(f.Plan, default);

        Assert.DoesNotContain(mine, f.Store.Rows);
        Assert.Null(other.StartsAt);
        Assert.Contains(f.Notices, n => n == "Kế hoạch làm việc đã hủy");
    }

    // ---- The work order ----

    [Fact]
    public async Task Locking_by_someone_else_gives_the_person_in_charge_the_work_order_with_the_crew_and_rings_their_phone_when_a_template_is_set()
    {
        var f = new Fixture(required: 2);
        f.ZnsSettings.WorkOrderTemplateId = "654321";
        f.ZnsSettings.MiniAppUrl = "https://zalo.me/s/APP/";
        f.Plan.ResponsibleAccount.PhoneNumber = "0911222333";
        f.Plan.StartsAt = At(6);
        f.Invited(f.Lan).State = WorkDayMemberState.Accepted;
        f.Invited(f.Minh).State = WorkDayMemberState.ConfirmedOnBehalf;
        var services = Build(f, Owner());

        var locked = await services.Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(ConfirmShort: false), default);

        Assert.True(locked.IsSuccess);
        var order = Assert.Single(f.NoticeTypes.Select((type, index) => (type, index)).Where(x => x.type == NotificationTypes.WorkDayPlanOrder));
        Assert.Equal("Lệnh làm việc KNL000001", f.Notices[order.index]);
        Assert.Contains("Lan", f.Bodies[order.index]);
        Assert.Contains("Minh", f.Bodies[order.index]);
        Assert.Contains("B01", f.Bodies[order.index]);
        Assert.Contains("mở điểm danh", f.Bodies[order.index]);
        var message = Assert.Single(f.Zns);
        Assert.Equal(("84911222333", "654321", "2"), (message.PhoneNumber, message.TemplateId, message.Data["crew_count"]));
        Assert.Equal($"https://zalo.me/s/APP/manage/work-plans?plan={f.Plan.Id}", message.Data["link"]);
    }

    [Fact]
    public async Task The_person_in_charge_who_locks_gets_no_work_order_and_no_template_means_no_message()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan).State = WorkDayMemberState.Accepted;
        var manager = Manager(f.Zone.Id);
        f.Plan.ResponsibleAccountId = manager.AccountId;

        await Build(f, manager).Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(), default);

        Assert.DoesNotContain(NotificationTypes.WorkDayPlanOrder, f.NoticeTypes);
        Assert.Empty(f.Zns);

        var g = new Fixture(required: 1);
        g.Plan.ResponsibleAccount.PhoneNumber = "0911222333";
        g.Invited(g.Lan).State = WorkDayMemberState.Accepted;
        await Build(g, Owner()).Staffing.LockAsync(g.Plan.Id, new LockWorkDayPlanRequest(), default);
        Assert.Contains(NotificationTypes.WorkDayPlanOrder, g.NoticeTypes);
        Assert.Empty(g.Zns);
    }

    // ---- "Chốt kế hoạch" of a harvest plan locks the crews ----

    private (HarvestPlan Harvest, WorkDayPlan Second) Harvest(Fixture f, int secondRequired, int secondPresent)
    {
        var second = OtherPlan(f, "KNL000002", At(6), At(10));
        second.RequiredPeople = secondRequired;
        second.ResponsibleAccountId = Guid.NewGuid();
        second.ResponsibleAccount = new Account { DisplayName = "Quản lý 2" };
        for (var i = 0; i < secondPresent; i++)
        {
            second.OutsiderHires.Add(new PlanOutsiderHire { People = 1 });
        }

        var harvest = new HarvestPlan
        {
            Code = "KHT000001",
            Lines = [new HarvestPlanLine { LineNumber = 1, Raft = f.Raft, RaftId = f.Raft.Id, WorkDayPlan = f.Plan }, new HarvestPlanLine { LineNumber = 2, Raft = f.OtherRaft, RaftId = f.OtherRaft.Id, WorkDayPlan = second }],
        };
        return (harvest, second);
    }

    [Fact]
    public async Task Confirming_with_every_raft_full_locks_every_open_plan_and_hands_each_person_in_charge_the_work_order()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan).State = WorkDayMemberState.Accepted;
        f.Plan.Status = WorkDayPlanStatus.Ready;
        var (harvest, second) = Harvest(f, secondRequired: 1, secondPresent: 1);
        var link = Build(f, Owner()).Link;

        var (locked, error) = await link.LockForConfirmAsync(harvest, confirmShort: false, default);

        Assert.Null(error);
        Assert.Equal([f.Plan, second], locked);
        Assert.All(locked, p => Assert.Equal(WorkDayPlanStatus.Locked, p.Status));
        Assert.Equal(2, f.NoticeTypes.Count(t => t == NotificationTypes.WorkDayPlanOrder));
    }

    [Fact]
    public async Task A_short_raft_answers_the_question_with_the_list_and_nothing_is_locked()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan).State = WorkDayMemberState.Accepted;
        f.Plan.Status = WorkDayPlanStatus.Ready;
        var (harvest, second) = Harvest(f, secondRequired: 3, secondPresent: 2);

        var (locked, error) = await Build(f, Owner()).Link.LockForConfirmAsync(harvest, confirmShort: false, default);

        Assert.Empty(locked);
        Assert.Equal(("CONFIRM_SHORT", ErrorKind.Conflict), (error!.Details!["reasonCode"], error.Kind));
        Assert.Contains("Bè B02 còn thiếu 1 người", error.Message.Text);
        var listed = Assert.Single(Assert.IsType<List<ShortWorkDayPlan>>(error.Details["plans"]));
        Assert.Equal(new ShortWorkDayPlan(second.Id, "KNL000002", "B02", 3, 2, 1), listed);
        Assert.Equal((WorkDayPlanStatus.Ready, WorkDayPlanStatus.Ready), (f.Plan.Status, second.Status));
        Assert.DoesNotContain(NotificationTypes.WorkDayPlanOrder, f.NoticeTypes);
    }

    [Fact]
    public async Task With_confirm_short_every_open_plan_is_locked_and_the_plans_already_locked_or_running_stay()
    {
        var f = new Fixture(required: 1);
        f.ZnsSettings.WorkOrderTemplateId = "654321";
        var (harvest, second) = Harvest(f, secondRequired: 3, secondPresent: 2);
        second.ResponsibleAccount.PhoneNumber = "0911222333";
        var third = OtherPlan(f, "KNL000003", At(11), At(12));
        third.Status = WorkDayPlanStatus.InProgress;
        harvest.Lines.Add(new HarvestPlanLine { LineNumber = 3, Raft = f.Raft, RaftId = f.Raft.Id, WorkDayPlan = third });
        harvest.Lines.Add(new HarvestPlanLine { LineNumber = 4, Raft = f.Raft, RaftId = f.Raft.Id });
        var link = Build(f, Owner()).Link;

        var (locked, error) = await link.LockForConfirmAsync(harvest, confirmShort: true, default);
        foreach (var plan in locked)
        {
            link.QueueWorkOrder(plan);
        }

        Assert.Null(error);
        Assert.Equal([f.Plan, second], locked);
        Assert.Equal((WorkDayPlanStatus.Locked, WorkDayPlanStatus.Locked, WorkDayPlanStatus.InProgress), (f.Plan.Status, second.Status, third.Status));
        Assert.Equal(2, f.NoticeTypes.Count(t => t == NotificationTypes.WorkDayPlanOrder));
        Assert.Equal("654321", Assert.Single(f.Zns).TemplateId);
    }

    [Fact]
    public async Task A_plan_that_cannot_be_locked_refuses_the_whole_confirmation_before_any_plan_is_touched()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan).State = WorkDayMemberState.Accepted;
        f.Plan.Status = WorkDayPlanStatus.Ready;
        var (harvest, second) = Harvest(f, secondRequired: 1, secondPresent: 1);
        second.WorkDate = Today.AddDays(-1);

        var (locked, error) = await Build(f, Owner()).Link.LockForConfirmAsync(harvest, confirmShort: true, default);

        Assert.Empty(locked);
        Assert.Equal("PAST_DAY", error!.Details!["reasonCode"]);
        Assert.Equal((WorkDayPlanStatus.Ready, WorkDayPlanStatus.Ready), (f.Plan.Status, second.Status));
        Assert.DoesNotContain(NotificationTypes.WorkDayPlanOrder, f.NoticeTypes);
        Assert.DoesNotContain(NotificationTypes.WorkDayPlanChanged, f.NoticeTypes);
    }
}
