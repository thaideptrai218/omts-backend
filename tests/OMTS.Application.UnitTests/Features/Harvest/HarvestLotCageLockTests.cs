using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>Owner decision of 30/11/2026: the cages of a recorded lot are the cages weighed at the port, so no correction changes them.</summary>
public class HarvestLotCageLockTests
{
    private static readonly HarvestLot Lot = new() { LotCode = "LTH000001", CageCount = 19.5m };

    [Fact]
    public void Another_number_of_cages_is_refused_naming_the_lot()
    {
        var refusal = HarvestLotCageLock.Refusal(Lot, 20m);
        Assert.Equal(ErrorKind.Conflict, refusal!.Kind);
        Assert.Equal(HarvestLotCageLock.Reason, refusal.Details!["reasonCode"]);
        Assert.Equal("LTH000001", refusal.Details["lotCode"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("19.5")]
    [InlineData("19.50")] // the same value at another scale
    public void The_same_cages_or_none_sent_pass(string? sent) =>
        Assert.Null(HarvestLotCageLock.Refusal(Lot, sent is null ? null : decimal.Parse(sent, System.Globalization.CultureInfo.InvariantCulture)));
}
