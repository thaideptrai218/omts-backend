using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>
/// Owner decision of 30/11/2026: a lot is weighed as Lồng 1 … the cages counted at the harvest on each side, and the two sides are compared by cage number. Owner decision of 02/12/2026: fewer or more
/// cages than counted are weighed too, a cage over the count only when asked for by its number.
/// </summary>
public class LotCageSlotsTests
{
    [Theory]
    [InlineData(20, 20)]
    [InlineData(19.5, 20)] // an older lot counted with a half
    [InlineData(1, 1)]
    public void The_slots_are_the_harvested_cages_rounded_up(decimal cages, int slots) =>
        Assert.Equal(slots, LotCageSlots.Of(new HarvestLot { CageCount = cages }));

    [Fact]
    public void A_cage_sent_without_a_number_takes_the_lowest_free_slot() =>
        Assert.Equal(2, LotCageSlots.Next([1, 3], 5, null).Value);

    [Fact]
    public void A_cage_asked_for_by_number_takes_it_when_free() =>
        Assert.Equal(4, LotCageSlots.Next([1, 2], 5, 4).Value);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(HarvestLotCage.MaxCages + 1)]
    [InlineData(2)] // already weighed: correct it instead
    [InlineData(7)] // already weighed over the count
    public void A_number_out_of_range_or_weighed_is_refused(int asked)
    {
        var result = LotCageSlots.Next([1, 2, 7], 5, asked);
        Assert.False(result.IsSuccess);
        Assert.Equal(LotCageSlots.NumberField, result.Error!.Details!["field"]);
    }

    [Fact]
    public void A_cage_over_the_count_is_weighed_when_asked_for_by_its_number() =>
        Assert.Equal(6, LotCageSlots.Next([1, 2, 3, 4, 5], 5, 6).Value);

    [Fact]
    public void The_difference_names_the_slots_left_out_and_the_cages_over_the_count()
    {
        var (missing, extra) = LotCageSlots.Difference([1, 2, 4, 7, 6], 5);
        Assert.Equal([3, 5], missing);
        Assert.Equal([6, 7], extra);
    }

    [Fact]
    public void A_cage_over_the_count_is_not_taken_without_its_number() =>
        Assert.Equal(HarvestLotWeighingService.CagesField, LotCageSlots.Next([1, 2, 3], 3, null).Error!.Details!["field"]);
}
