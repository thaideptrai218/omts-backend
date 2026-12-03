using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>Cage numbers are numbers of the weighing sheet (decision of 03/12/2026): the lowest free number of the sheet, or the one asked for; the lot only counts its cages.</summary>
public class SheetCageNumbersTests
{
    [Fact]
    public void A_cage_sent_without_a_number_takes_the_lowest_free_number_of_the_sheet() =>
        Assert.Equal(2, SheetCageNumbers.Next([1, 3], null).Value);

    [Fact]
    public void Two_sheets_of_one_lot_each_number_their_cages_from_one()
    {
        var lot = new HarvestLot { LotCode = "TH-1", CageCount = 4 };
        var (first, second) = (LotSheetFactory.Next(lot, null), LotSheetFactory.Next(lot, null));
        first.Cages.Add(new HarvestLotCage { Number = 1, Kg = 40m });
        first.Cages.Add(new HarvestLotCage { Number = 2, Kg = 41m });

        Assert.Equal(3, SheetCageNumbers.Next(first.Cages.Select(c => c.Number), null).Value);
        Assert.Equal(1, SheetCageNumbers.Next(second.Cages.Select(c => c.Number), null).Value);
    }

    [Fact]
    public void A_sheet_takes_more_cages_than_the_lot_counted_at_the_harvest() =>
        Assert.Equal(6, SheetCageNumbers.Next(Enumerable.Range(1, 5), null).Value);

    [Fact]
    public void A_cage_asked_for_by_number_takes_it_when_free() =>
        Assert.Equal(4, SheetCageNumbers.Next([1, 2], 4).Value);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(HarvestLotCage.MaxCages + 1)]
    [InlineData(2)] // already weighed: correct it instead
    public void A_number_out_of_range_or_weighed_is_refused(int asked)
    {
        var result = SheetCageNumbers.Next([1, 2, 7], asked);

        Assert.False(result.IsSuccess);
        Assert.Equal(SheetCageNumbers.NumberField, result.Error!.Details!["field"]);
    }

    [Fact]
    public void A_full_sheet_takes_no_cage_without_a_number() =>
        Assert.Equal(SheetCageNumbers.CagesField, SheetCageNumbers.Next(Enumerable.Range(1, HarvestLotCage.MaxCages), null).Error!.Details!["field"]);

    [Theory]
    [InlineData(20, 20)]
    [InlineData(19.5, 20)] // an older lot counted with a half
    [InlineData(1, 1)]
    public void The_lot_counts_its_harvested_cages_rounded_up(decimal cages, int harvested) =>
        Assert.Equal(harvested, LotCageCount.Harvested(new HarvestLot { CageCount = cages }));

    [Fact]
    public void The_lot_counts_the_cages_weighed_over_every_sheet_against_the_harvest()
    {
        var lot = new HarvestLot { LotCode = "TH-1", CageCount = 3 };
        var (first, second) = (LotSheetFactory.Next(lot, null), LotSheetFactory.Next(lot, null));
        first.Cages.Add(new HarvestLotCage { Number = 1, Kg = 40m });
        second.Cages.Add(new HarvestLotCage { Number = 1, Kg = 41m });

        Assert.Equal((3, 2, -1), (LotCageCount.Harvested(lot), LotCageCount.Weighed(lot), LotCageCount.Difference(lot)));

        second.Cages.Add(new HarvestLotCage { Number = 2, Kg = 41m });
        second.Cages.Add(new HarvestLotCage { Number = 3, Kg = 41m });
        Assert.Equal(1, LotCageCount.Difference(lot));
    }
}
