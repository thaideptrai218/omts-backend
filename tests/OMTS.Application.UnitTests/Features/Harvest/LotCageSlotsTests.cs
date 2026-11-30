using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>Owner decision of 30/11/2026: a lot is weighed as Lồng 1 … the cages counted at the harvest on each side, and the two sides are compared by cage number.</summary>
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
    [InlineData(6)]
    [InlineData(2)] // already weighed: correct it instead
    public void A_number_outside_the_slots_or_weighed_is_refused(int asked)
    {
        var result = LotCageSlots.Next([1, 2], 5, asked);
        Assert.False(result.IsSuccess);
        Assert.Equal(LotCageSlots.NumberField, result.Error!.Details!["field"]);
    }

    [Fact]
    public void Every_slot_weighed_refuses_one_more_cage() =>
        Assert.Equal(HarvestLotWeighingService.CagesField, LotCageSlots.Next([1, 2, 3], 3, null).Error!.Details!["field"]);
}
