using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Harvest.Plans;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>A lot recorded from a plan line takes the lanes the form sends; only a line that still holds a lane list keeps the lot to the lanes of that list that were not left out.</summary>
public sealed class HarvestPlannedLanesTests
{
    private readonly Raft raft = new() { Code = "B1-01" };
    private readonly HarvestPlan plan = new() { Code = "KHT000001" };

    private PlannedHarvest Planned(params (int Number, bool Skipped)[] planned)
    {
        var line = new HarvestPlanLine { Plan = plan, Raft = raft };
        foreach (var (number, skipped) in planned)
        {
            line.Lanes.Add(new HarvestPlanLane { Line = line, Lane = new Lane { LaneNumber = number }, SkippedAt = skipped ? DateTimeOffset.UnixEpoch : null });
        }

        return new PlannedHarvest(plan, line, planned.Where(p => !p.Skipped).Select(p => p.Number).Order().ToList());
    }

    [Fact]
    public void A_line_without_lanes_takes_any_lane_of_the_raft()
    {
        Assert.Null(HarvestLotRecordingService.PlannedLanesRefusal(Planned(), [1, 7, 30], raft));
    }

    [Fact]
    public void A_form_that_sends_no_lanes_is_left_to_the_field_check()
    {
        Assert.Null(HarvestLotRecordingService.PlannedLanesRefusal(Planned((1, false)), null, raft));
        Assert.Null(HarvestLotRecordingService.PlannedLanesRefusal(Planned((1, false)), [], raft));
    }

    [Fact]
    public void A_line_with_a_lane_list_takes_a_subset_of_its_lanes()
    {
        Assert.Null(HarvestLotRecordingService.PlannedLanesRefusal(Planned((1, false), (2, false), (3, false)), [3, 1], raft));
    }

    [Fact]
    public void A_lane_outside_the_list_or_left_out_of_the_line_is_refused_with_MSG_PLAN_01_on_the_lanes()
    {
        var refused = HarvestLotRecordingService.PlannedLanesRefusal(Planned((1, false), (2, true)), [2, 5, 5, 1], raft)!;

        Assert.Equal((ErrorKind.Conflict, "MSG-PLAN-01"), (refused.Kind, refused.Message.Code));
        Assert.Equal("Lanes", refused.Details!["field"]);
        Assert.Equal(new[] { 2, 5 }, (IReadOnlyList<int>)refused.Message.Parameters!["lane_numbers"]!);
    }
}
