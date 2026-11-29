using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Cultivation.Seeding;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>Whether a Seeding plan can be made for a raft: the verdict follows the rules of the seeding session, and the lanes offered are the ones the session offers.</summary>
public sealed class WorkDayPlanSeedingChecksTests
{
    private static SeedingRaftFacts Facts(bool openCycle = true, bool completed = false, bool zoneSeed = true, string? kind = null, int lanes = 3) =>
        new(openCycle, completed, zoneSeed, kind, lanes);

    [Fact]
    public void A_raft_with_seed_in_the_zone_and_free_lanes_can_be_seeded()
    {
        Assert.Null(WorkDayPlanSeedingChecks.Verdict("B01", Facts()));
    }

    [Fact]
    public void A_raft_without_a_cycle_can_be_seeded_when_the_zone_has_a_ready_nursery_batch()
    {
        Assert.Null(WorkDayPlanSeedingChecks.Verdict("B01", Facts(openCycle: false, zoneSeed: true, lanes: 4)));
    }

    [Fact]
    public void A_raft_without_a_cycle_in_a_zone_without_seed_has_no_seed_lot()
    {
        var verdict = WorkDayPlanSeedingChecks.Verdict("B01", Facts(openCycle: false, zoneSeed: false));
        Assert.Equal(WorkDayPlanSeedingChecks.NoSeedLot, verdict!.Value.Code);
    }

    [Fact]
    public void A_raft_whose_kind_has_no_seed_left_in_the_zone_has_no_seed_lot_and_the_sentence_names_the_kind()
    {
        var verdict = WorkDayPlanSeedingChecks.Verdict("B01", Facts(zoneSeed: false, kind: "Hàu Thái Bình Dương"));
        Assert.Equal(WorkDayPlanSeedingChecks.NoSeedLot, verdict!.Value.Code);
        Assert.Contains("Hàu Thái Bình Dương", verdict.Value.Text);
    }

    [Fact]
    public void A_raft_with_no_seedable_lane_has_no_free_lane()
    {
        Assert.Equal(WorkDayPlanSeedingChecks.NoFreeLane, WorkDayPlanSeedingChecks.Verdict("B01", Facts(lanes: 0))!.Value.Code);
    }

    [Fact]
    public void A_cycle_whose_seeding_is_complete_takes_no_new_session()
    {
        Assert.Equal(WorkDayPlanSeedingChecks.NoFreeLane, WorkDayPlanSeedingChecks.Verdict("B01", Facts(completed: true))!.Value.Code);
    }

    [Fact]
    public void The_sentence_names_the_raft()
    {
        Assert.Contains("B07", WorkDayPlanSeedingChecks.Verdict("B07", Facts(lanes: 0))!.Value.Text);
    }

    private static Raft RaftWithLanes(params Lane[] lanes)
    {
        var raft = new Raft { Code = "B01" };
        foreach (var lane in lanes)
        {
            lane.RaftId = raft.Id;
            raft.Lanes.Add(lane);
        }

        return raft;
    }

    private static Lane InUse(int number) => new() { LaneNumber = number, StatusId = StatusIds.Lane.InUse };

    [Fact]
    public void Seedable_lanes_skip_a_lane_at_100_percent_and_a_lane_being_harvested()
    {
        var (a, b, c) = (InUse(1), InUse(2), InUse(3));
        var raft = RaftWithLanes(a, b, c);
        var states = new Dictionary<Guid, LaneState> { [a.Id] = LaneState.NotSeeded, [b.Id] = LaneState.Growing, [c.Id] = LaneState.BeingHarvested };
        var percents = new Dictionary<Guid, LanePercents> { [a.Id] = new(0m, null), [b.Id] = new(100m, null), [c.Id] = new(50m, null) };
        var day = new LaneDay(null, states, new HashSet<Guid>(), percents);

        Assert.Equal([1], SeedingLaneRules.SeedableNumbers(raft, day, seedingCompleted: false));
    }

    [Fact]
    public void After_the_seeding_is_complete_only_a_lane_still_not_seeded_is_offered()
    {
        var (a, b) = (InUse(1), InUse(2));
        var raft = RaftWithLanes(a, b);
        var states = new Dictionary<Guid, LaneState> { [a.Id] = LaneState.NotSeeded, [b.Id] = LaneState.Growing };
        var day = new LaneDay(null, states, new HashSet<Guid>());

        Assert.Equal([1], SeedingLaneRules.SeedableNumbers(raft, day, seedingCompleted: true));
        Assert.Equal([1, 2], SeedingLaneRules.SeedableNumbers(raft, day, seedingCompleted: false));
    }
}
