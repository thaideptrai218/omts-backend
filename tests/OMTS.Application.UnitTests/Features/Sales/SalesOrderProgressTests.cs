using OMTS.Application.Features.Sales.Orders;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>What was ordered in cages, for an order that keeps the cages of its buyer as kg.</summary>
public class SalesOrderProgressTests
{
    private static readonly Guid Kg = Guid.NewGuid();

    [Fact]
    public void Kg_made_from_cages_give_the_cages_back()
    {
        var progress = Assert.Single(SalesOrderViews.Progress([Line(Kg, "kg", 200m, kgPerCage: 10m), Line(Kg, "kg", 150m, kgPerCage: 12.5m)]));

        Assert.Equal((350m, 32m), (progress.Ordered, progress.OrderedCages));
    }

    [Fact]
    public void Cages_are_themselves_and_kg_that_are_no_whole_cages_go_to_a_hundredth()
    {
        var progress = SalesOrderViews.Progress([Line(Guid.NewGuid(), "Lồng", 20m, kgPerCage: 10m, factor: 10m), Line(Kg, "kg", 100m, kgPerCage: 15m)]);

        Assert.Equal([20m, 6.67m], progress.Select(p => p.OrderedCages));
    }

    [Fact]
    public void The_cages_are_not_known_when_the_kg_of_one_cage_is_not() =>
        Assert.Null(Assert.Single(SalesOrderViews.Progress([Line(Kg, "kg", 200m, kgPerCage: 10m), Line(Kg, "kg", 50m, kgPerCage: null)])).OrderedCages);

    private static SalesOrderLineView Line(Guid unitId, string unitName, decimal quantity, decimal? kgPerCage, decimal factor = 1m) => new(
        Guid.NewGuid(), 1, Guid.NewGuid(), "HAU", "Hàu", unitId, unitName, unitName, factor, quantity, 30_000, 30_000, quantity * 30_000, 0, null, KgPerCage: kgPerCage);
}
