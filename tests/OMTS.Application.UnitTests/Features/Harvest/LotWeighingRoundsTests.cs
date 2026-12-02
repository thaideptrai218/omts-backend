using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>Owner decision of 02/12/2026: the trader reports cages weighed wrong or left out, and the cooperative answers each by its sheet or with a reason.</summary>
public class LotWeighingRoundsTests
{
    private static HarvestLotCageDispute Reported(decimal cooperativeKg) => new() { CageNumber = 1, CooperativeKg = cooperativeKg, TraderKg = 39.5m };

    [Fact]
    public void A_cage_at_another_kg_is_weighed_again_with_or_without_a_note()
    {
        Assert.Equal((CageDisputeAnswer.Reweighed, 40m), LotWeighingRounds.AnswerTo(Reported(41m), 40m, null));
        Assert.Equal((CageDisputeAnswer.Reweighed, 40m), LotWeighingRounds.AnswerTo(Reported(41m), 40m, "Cân lại"));
    }

    [Fact]
    public void A_cage_at_the_same_kg_is_kept_only_with_a_reason()
    {
        Assert.Null(LotWeighingRounds.AnswerTo(Reported(41m), 41m, null));
        Assert.Equal((CageDisputeAnswer.Kept, 41m), LotWeighingRounds.AnswerTo(Reported(41m), 41m, "Đã cân lại, đúng"));
    }

    [Fact]
    public void A_cage_left_out_is_weighed_or_left_out_with_a_reason()
    {
        Assert.Equal((CageDisputeAnswer.Reweighed, 40m), LotWeighingRounds.AnswerTo(Reported(0m), 40m, null));
        Assert.Null(LotWeighingRounds.AnswerTo(Reported(0m), null, null));
        Assert.Equal((CageDisputeAnswer.Kept, 0m), LotWeighingRounds.AnswerTo(Reported(0m), null, "Lồng rách"));
    }

    [Fact]
    public void A_reported_cage_taken_off_the_sheet_needs_a_reason()
    {
        Assert.Null(LotWeighingRounds.AnswerTo(Reported(41m), null, null));
        Assert.Equal((CageDisputeAnswer.Reweighed, 0m), LotWeighingRounds.AnswerTo(Reported(41m), null, "Cân nhầm lồng của lô khác"));
    }

    [Fact]
    public void A_reason_over_the_limit_is_no_answer() =>
        Assert.Null(LotWeighingRounds.AnswerTo(Reported(41m), 40m, new string('a', LotWeighingRounds.MaxNoteLength + 1)));

    [Theory]
    [InlineData(1, true)] // weighed
    [InlineData(2, true)] // counted at the harvest, left out by the cooperative
    [InlineData(3, true)] // over the count, weighed by the trader
    [InlineData(5, true)] // over the count, weighed by the cooperative
    [InlineData(4, false)]
    [InlineData(0, false)]
    public void A_cage_of_the_sheet_may_be_reported(int number, bool allowed)
    {
        var lot = new HarvestLot { CageCount = 2 };
        lot.Cages.Add(new HarvestLotCage { Number = 1, Kg = 41m });
        lot.Cages.Add(new HarvestLotCage { Number = 5, Kg = 42m });
        lot.TraderCages.Add(new HarvestLotTraderCage { Number = 3, Kg = 40m });
        Assert.Equal(allowed, LotWeighingRounds.MayReport(lot, number));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3 }, "")]
    [InlineData(new[] { 1, 3 }, " (thiếu 1 lồng: 2 so với lúc thu)")]
    [InlineData(new[] { 1, 2, 3, 5, 4 }, " (thừa 2 lồng: 4, 5 so với lúc thu)")]
    [InlineData(new[] { 1, 4 }, " (thiếu 2 lồng: 2, 3; thừa 1 lồng: 4 so với lúc thu)")]
    public void The_notice_to_the_trader_names_the_cages_left_out_and_over_the_count(int[] numbers, string text)
    {
        var lot = new HarvestLot { CageCount = 3 };
        foreach (var number in numbers)
        {
            lot.Cages.Add(new HarvestLotCage { Number = number, Kg = 40m });
        }

        Assert.Equal(text, HarvestWeighingNotifier.DifferenceText(lot));
    }

    [Fact]
    public void The_notice_names_the_first_cages_of_a_long_list()
    {
        var lot = new HarvestLot { CageCount = 30 };
        lot.Cages.Add(new HarvestLotCage { Number = 1, Kg = 40m });
        Assert.Equal(" (thiếu 29 lồng: 2, 3, 4, 5, 6, 7, 8, 9, 10, 11… so với lúc thu)", HarvestWeighingNotifier.DifferenceText(lot));
    }
}
