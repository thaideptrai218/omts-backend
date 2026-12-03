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
    [InlineData(1, true)] // weighed by the cooperative
    [InlineData(3, true)] // weighed only by the trader
    [InlineData(5, true)] // another cage of the cooperative
    [InlineData(4, false)]
    [InlineData(0, false)]
    public void A_cage_of_the_sheet_may_be_reported(int number, bool allowed)
    {
        var sheet = new HarvestLotWeighingSheet();
        sheet.Cages.Add(new HarvestLotCage { Number = 1, Kg = 41m });
        sheet.Cages.Add(new HarvestLotCage { Number = 5, Kg = 42m });
        sheet.TraderCages.Add(new HarvestLotTraderCage { Number = 3, Kg = 40m });
        Assert.Equal(allowed, LotWeighingRounds.MayReport(sheet, number));
    }

    [Fact]
    public void The_rounds_of_two_sheets_are_counted_apart()
    {
        var lot = new HarvestLot { LotCode = "TH-1" };
        var (first, second) = (LotSheetFactory.Next(lot, null), LotSheetFactory.Next(lot, null));
        first.CageDisputes.Add(new HarvestLotCageDispute { Round = 1, CageNumber = 1 });
        first.CageDisputes.Add(new HarvestLotCageDispute { Round = 2, CageNumber = 1 });

        Assert.Equal(2, LotWeighingRounds.Latest(first)[0].Round);
        Assert.Empty(LotWeighingRounds.Latest(second));
        Assert.Single(LotWeighingRounds.Open(first));
        Assert.Empty(LotWeighingRounds.Open(second));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3 }, "")]
    [InlineData(new[] { 1, 3 }, " (thiếu 1 lồng so với lúc thu)")]
    [InlineData(new[] { 1, 2, 3, 5, 4 }, " (thừa 2 lồng so với lúc thu)")]
    public void The_notice_to_the_trader_of_a_lot_with_one_sheet_says_how_many_cages_are_left_out_or_over_the_count(int[] numbers, string text)
    {
        var lot = new HarvestLot { LotCode = "TH-1", CageCount = 3 };
        var sheet = LotSheetFactory.Next(lot, null);
        foreach (var number in numbers)
        {
            sheet.Cages.Add(new HarvestLotCage { Number = number, Kg = 40m });
        }

        Assert.Equal(text, HarvestWeighingNotifier.DifferenceText(lot));
    }

    [Fact]
    public void The_notice_of_a_lot_with_several_sheets_names_no_difference_as_the_other_cages_are_other_traders()
    {
        var lot = new HarvestLot { LotCode = "TH-1", CageCount = 30 };
        LotSheetFactory.Next(lot, null).Cages.Add(new HarvestLotCage { Number = 1, Kg = 40m });
        LotSheetFactory.Next(lot, null);

        Assert.Equal(string.Empty, HarvestWeighingNotifier.DifferenceText(lot));
    }
}
