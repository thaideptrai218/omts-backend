using OMTS.Application.Features.Harvest.Plans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using static OMTS.Application.Features.Harvest.Plans.HarvestPlanAction;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>The rules of a harvest plan: the state of a lane and a line, the status moves after a lot or a lane left out, the buttons of each caller, and the lanes two open plans both want.</summary>
public class HarvestPlanRulesTests
{
    private const int Draft = StatusIds.HarvestPlan.Draft;
    private const int Assigned = StatusIds.HarvestPlan.Assigned;
    private const int Received = StatusIds.HarvestPlan.Received;
    private const int HandedOver = StatusIds.HarvestPlan.HandedOver;
    private const int Harvesting = StatusIds.HarvestPlan.Harvesting;
    private const int Completed = StatusIds.HarvestPlan.Completed;
    private const int Cancelled = StatusIds.HarvestPlan.Cancelled;

    private static readonly HarvestPlanCaller Owner = new(IsOwner: true, CanEdit: true, CanDelete: true);
    private static readonly HarvestPlanCaller Manager = new(IsOwner: false, CanEdit: false, CanDelete: false);

    private static IReadOnlyList<HarvestPlanAction> Buttons(int status, HarvestPlanCaller caller, bool hasLot = false, bool canHarvestNow = false) =>
        HarvestPlanRules.AllowedActions(status, caller, hasLot, canHarvestNow);

    private static PlanLineFacts Open(int lanes = 2) => new(false, lanes, 0);
    private static PlanLineFacts WithLot(int lanes = 2) => new(true, lanes, 0);
    private static PlanLineFacts AllSkipped(int lanes = 2) => new(false, lanes, lanes);
    private static PlanLineFacts SomeSkipped(int lanes = 2) => new(false, lanes, 1);

    // ---- The order ----

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void A_plan_serves_exactly_one_order(int orders, bool expected) =>
        Assert.Equal(expected, HarvestPlanRules.ServesOneOrder([.. Enumerable.Range(0, orders).Select(_ => Guid.NewGuid())]));

    [Fact]
    public void A_plan_with_a_lot_takes_no_other_order()
    {
        var (stored, other) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.True(HarvestPlanRules.OrderLocked(hasLot: true, [stored], [other]));
        Assert.False(HarvestPlanRules.OrderLocked(hasLot: true, [stored], [stored]));
        Assert.False(HarvestPlanRules.OrderLocked(hasLot: false, [stored], [other]));
    }

    [Fact]
    public void An_older_plan_with_several_orders_and_a_lot_can_be_brought_down_to_one_of_them()
    {
        var (kept, dropped) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.False(HarvestPlanRules.OrderLocked(hasLot: true, [kept, dropped], [kept]));
        Assert.False(HarvestPlanRules.OrderLocked(hasLot: true, [], [kept]));
    }

    // ---- The person in charge and the cages ----

    [Theory]
    [InlineData(null, 10d, false)]
    [InlineData(0d, 10d, false)]
    [InlineData(10d, 9.99d, false)]
    [InlineData(10d, 10d, true)]
    [InlineData(10d, 12d, true)]
    public void A_plan_has_enough_cages_once_the_cages_of_its_order_are_recorded(double? ordered, double harvested, bool expected) =>
        Assert.Equal(expected, HarvestPlanRules.EnoughCages((decimal?)ordered, (decimal)harvested));

    [Fact]
    public void Who_made_the_plan_is_in_charge_until_someone_is_chosen()
    {
        var (maker, chosen) = (Guid.NewGuid(), Guid.NewGuid());
        var plan = new HarvestPlan { CreatedByAccountId = maker };

        Assert.True(HarvestPlanRules.IsInCharge(plan, maker));
        plan.ResponsibleAccountId = chosen;
        Assert.Equal((true, false, false), (HarvestPlanRules.IsInCharge(plan, chosen), HarvestPlanRules.IsInCharge(plan, maker), HarvestPlanRules.IsInCharge(plan, null)));
    }

    [Fact]
    public void A_closed_line_is_done_without_a_lot_and_a_plan_of_lots_and_closed_lines_is_completed()
    {
        var closed = new PlanLineFacts(false, 0, 0, Closed: true);

        Assert.True(HarvestPlanRules.LineDone(closed));
        Assert.False(HarvestPlanRules.LineLocked(closed));
        Assert.Equal(HarvestPlanLineState.Skipped, HarvestPlanRules.LineState(closed));
        Assert.Equal([Completed], HarvestPlanRules.Settle(Harvesting, [WithLot(), closed], allDoneBefore: false));
        Assert.Equal([Harvesting], HarvestPlanRules.Settle(Completed, [Open(), closed], allDoneBefore: true));
    }

    [Fact]
    public void Enough_cages_is_offered_only_while_the_plan_is_harvested_and_only_to_who_may()
    {
        Assert.Contains(EnoughCages, HarvestPlanRules.AllowedActions(Harvesting, Manager, hasLot: true, canHarvestNow: true, canFinish: true));
        Assert.DoesNotContain(EnoughCages, HarvestPlanRules.AllowedActions(Harvesting, Owner, hasLot: true, canHarvestNow: true));
        Assert.DoesNotContain(EnoughCages, HarvestPlanRules.AllowedActions(Completed, Manager, hasLot: true, canHarvestNow: false, canFinish: true));
        Assert.DoesNotContain(EnoughCages, HarvestPlanRules.AllowedActions(Draft, Owner, hasLot: false, canHarvestNow: false, canFinish: true));
    }

    // ---- Lanes and lines ----

    [Theory]
    [InlineData(false, false, HarvestPlanLaneState.Planned)]
    [InlineData(true, false, HarvestPlanLaneState.Harvested)]
    [InlineData(false, true, HarvestPlanLaneState.Skipped)]
    public void A_lane_is_harvested_when_it_is_in_the_lot_and_skipped_when_it_is_left_out(bool inLot, bool skipped, HarvestPlanLaneState expected) =>
        Assert.Equal(expected, HarvestPlanRules.LaneState(inLot, skipped));

    [Fact]
    public void A_line_is_done_with_its_lot_or_when_every_lane_is_left_out()
    {
        Assert.False(HarvestPlanRules.LineDone(Open()));
        Assert.False(HarvestPlanRules.LineDone(SomeSkipped()));
        Assert.True(HarvestPlanRules.LineDone(WithLot()));
        Assert.True(HarvestPlanRules.LineDone(AllSkipped()));
        Assert.Equal(HarvestPlanLineState.Open, HarvestPlanRules.LineState(SomeSkipped()));
        Assert.Equal(HarvestPlanLineState.Harvested, HarvestPlanRules.LineState(WithLot()));
        Assert.Equal(HarvestPlanLineState.Skipped, HarvestPlanRules.LineState(AllSkipped()));
    }

    [Fact]
    public void A_line_with_no_lanes_is_never_done_by_leaving_lanes_out()
    {
        Assert.False(HarvestPlanRules.LineDone(new PlanLineFacts(false, 0, 0)));
    }

    [Fact]
    public void A_line_is_locked_once_it_has_a_lot_or_a_lane_left_out()
    {
        Assert.False(HarvestPlanRules.LineLocked(Open()));
        Assert.True(HarvestPlanRules.LineLocked(WithLot()));
        Assert.True(HarvestPlanRules.LineLocked(SomeSkipped()));
    }

    // ---- Status moves ----

    [Fact]
    public void The_first_lot_of_a_confirmed_plan_starts_the_harvest()
    {
        Assert.Equal([Harvesting], HarvestPlanRules.Settle(Assigned, [WithLot(), Open()], allDoneBefore: false));
    }

    [Fact]
    public void The_first_lane_left_out_starts_the_harvest()
    {
        Assert.Equal([Harvesting], HarvestPlanRules.Settle(Assigned, [SomeSkipped(), Open()], allDoneBefore: false));
    }

    [Fact]
    public void A_confirmed_plan_with_nothing_recorded_stays_confirmed()
    {
        Assert.Empty(HarvestPlanRules.Settle(Assigned, [Open(), Open()], allDoneBefore: false));
    }

    [Fact]
    public void A_confirmed_plan_whose_every_line_is_done_goes_through_harvesting_to_completed()
    {
        Assert.Equal([Harvesting, Completed], HarvestPlanRules.Settle(Assigned, [WithLot()], allDoneBefore: false));
        Assert.Equal([Harvesting, Completed], HarvestPlanRules.Settle(Assigned, [AllSkipped(), AllSkipped(3)], allDoneBefore: false));
        Assert.Equal([Harvesting, Completed], HarvestPlanRules.Settle(Assigned, [WithLot(), AllSkipped()], allDoneBefore: false));
    }

    [Fact]
    public void A_harvesting_plan_completes_by_itself_when_the_last_line_is_done()
    {
        Assert.Equal([Completed], HarvestPlanRules.Settle(Harvesting, [WithLot(), WithLot()], allDoneBefore: false));
        Assert.Equal([Completed], HarvestPlanRules.Settle(Harvesting, [WithLot(), AllSkipped()], allDoneBefore: false));
    }

    [Fact]
    public void A_harvesting_plan_with_a_line_still_open_stays_harvesting()
    {
        Assert.Empty(HarvestPlanRules.Settle(Harvesting, [WithLot(), Open()], allDoneBefore: false));
        Assert.Empty(HarvestPlanRules.Settle(Harvesting, [WithLot(), SomeSkipped()], allDoneBefore: false));
    }

    [Fact]
    public void A_completed_plan_that_was_whole_opens_again_when_a_line_is_open_again()
    {
        Assert.Equal([Harvesting], HarvestPlanRules.Settle(Completed, [Open(), WithLot()], allDoneBefore: true));
    }

    [Fact]
    public void A_completed_plan_with_lanes_still_to_do_or_still_whole_stays_completed()
    {
        Assert.Empty(HarvestPlanRules.Settle(Completed, [Open(), WithLot()], allDoneBefore: false));
        Assert.Empty(HarvestPlanRules.Settle(Completed, [WithLot(), WithLot()], allDoneBefore: true));
    }

    [Fact]
    public void An_older_plan_still_received_or_handed_over_is_settled_like_the_new_flow()
    {
        Assert.Equal([Harvesting], HarvestPlanRules.Settle(Received, [WithLot(), Open()], allDoneBefore: false));
        Assert.Equal([Harvesting], HarvestPlanRules.Settle(HandedOver, [Open(), WithLot()], allDoneBefore: true));
        Assert.Equal([Completed], HarvestPlanRules.Settle(HandedOver, [WithLot(), AllSkipped()], allDoneBefore: true));
    }

    [Theory]
    [InlineData(Draft)]
    [InlineData(Cancelled)]
    public void A_draft_and_a_cancelled_plan_never_move_with_the_lines(int status)
    {
        Assert.Empty(HarvestPlanRules.Settle(status, [WithLot()], allDoneBefore: false));
    }

    [Fact]
    public void A_plan_with_no_lines_never_completes()
    {
        Assert.Empty(HarvestPlanRules.Settle(Harvesting, [], allDoneBefore: false));
        Assert.False(HarvestPlanRules.AllDone([]));
    }

    // ---- Status guards ----

    [Fact]
    public void Each_command_allows_its_statuses()
    {
        Assert.True(HarvestPlanRules.AllowsConfirm(Draft));
        Assert.False(HarvestPlanRules.AllowsConfirm(Assigned));
        Assert.False(HarvestPlanRules.AllowsConfirm(Harvesting));
        Assert.True(HarvestPlanRules.AllowsCancel(Draft));
        Assert.True(HarvestPlanRules.AllowsCancel(Assigned));
        Assert.True(HarvestPlanRules.AllowsCancel(Harvesting));
        Assert.False(HarvestPlanRules.AllowsCancel(Completed));
        Assert.False(HarvestPlanRules.AllowsCancel(Cancelled));
        Assert.True(HarvestPlanRules.AllowsHarvest(Assigned));
        Assert.True(HarvestPlanRules.AllowsHarvest(Harvesting));
        Assert.False(HarvestPlanRules.AllowsHarvest(Draft));
        Assert.False(HarvestPlanRules.AllowsHarvest(Completed));
        Assert.False(HarvestPlanRules.AllowsHarvest(Cancelled));
        Assert.True(HarvestPlanRules.AllowsUnskip(Assigned));
        Assert.True(HarvestPlanRules.AllowsUnskip(Harvesting));
        Assert.True(HarvestPlanRules.AllowsUnskip(Completed));
        Assert.False(HarvestPlanRules.AllowsUnskip(Draft));
        Assert.False(HarvestPlanRules.AllowsUnskip(Cancelled));
        Assert.True(HarvestPlanRules.AllowsEdit(Draft));
        Assert.True(HarvestPlanRules.AllowsEdit(Assigned));
        Assert.True(HarvestPlanRules.AllowsEdit(Harvesting));
        Assert.False(HarvestPlanRules.AllowsEdit(Completed));
        Assert.False(HarvestPlanRules.AllowsEdit(Cancelled));
    }

    // ---- Buttons ----

    [Fact]
    public void The_owner_edits_confirms_and_may_cancel_a_draft()
    {
        Assert.Equal([Edit, HarvestPlanAction.Confirm, Cancel], HarvestPlanRules.AllowedActions(Draft, Owner, hasLot: false, canHarvestNow: true));
    }

    [Fact]
    public void A_confirmed_plan_offers_the_harvest_at_once_and_the_cancel_while_no_lot_exists()
    {
        Assert.Equal([Edit, Cancel, HarvestPlanAction.Harvest, SkipLane], Buttons(Assigned, Owner, canHarvestNow: true));
        Assert.Equal([HarvestPlanAction.Harvest, SkipLane], Buttons(Assigned, Manager, canHarvestNow: true));
        // A reader (a caller that may not harvest in a zone of the plan) gets no button.
        Assert.Empty(Buttons(Assigned, Manager));
    }

    [Fact]
    public void A_plan_being_harvested_is_cancelled_only_while_no_lot_exists()
    {
        Assert.Equal([Edit, HarvestPlanAction.Harvest, SkipLane], Buttons(Harvesting, Owner, hasLot: true, canHarvestNow: true));
        Assert.Equal([Edit, Cancel], Buttons(Harvesting, Owner, hasLot: false));
    }

    [Fact]
    public void No_plan_offers_the_removed_steps()
    {
        foreach (var status in new[] { Draft, Assigned, Received, HandedOver, Harvesting, Completed })
        {
            var actions = Buttons(status, Owner, hasLot: true, canHarvestNow: true);
            Assert.DoesNotContain(HarvestPlanAction.Assign, actions);
            Assert.DoesNotContain(HarvestPlanAction.Receive, actions);
            Assert.DoesNotContain(HarvestPlanAction.HandOver, actions);
            Assert.DoesNotContain(Finish, actions);
        }
    }

    [Fact]
    public void A_plan_that_is_over_offers_nothing()
    {
        Assert.Empty(Buttons(Completed, Owner, hasLot: true));
        Assert.Empty(Buttons(Cancelled, Owner, canHarvestNow: true));
    }

    // ---- Clashes ----

    [Fact]
    public void A_lane_wanted_by_two_open_plans_is_a_clash_for_its_raft_and_the_other_plan()
    {
        var (raft, other) = (Guid.NewGuid(), Guid.NewGuid());
        var (lane1, lane2, lane3) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var wanted = new Dictionary<Guid, IReadOnlySet<Guid>> { [raft] = new HashSet<Guid> { lane1, lane2 } };

        var clashes = HarvestPlanRules.Clashes([(raft, lane2, "KHT000002"), (raft, lane3, "KHT000002"), (other, lane1, "KHT000003")], wanted);

        var clash = Assert.Single(clashes);
        Assert.Equal(raft, clash.RaftId);
        Assert.Equal([lane2], clash.LaneIds);
        Assert.Equal("KHT000002", clash.OtherPlanCode);
    }

    [Fact]
    public void Lanes_nobody_else_waits_on_are_no_clash()
    {
        var raft = Guid.NewGuid();
        var wanted = new Dictionary<Guid, IReadOnlySet<Guid>> { [raft] = new HashSet<Guid> { Guid.NewGuid() } };

        Assert.Empty(HarvestPlanRules.Clashes([(raft, Guid.NewGuid(), "KHT000002")], wanted));
    }
}
