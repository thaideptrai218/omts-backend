using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Sales.Products;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>The weighed kg of a lot are the truth: a sale or a disposal never takes more of a product off a lot than the ledger holds there (owner decision of 29/11/2026).</summary>
public sealed class ProductLotStockGuardTests
{
    private readonly InMemoryProductStock stock = new();
    private readonly Guid fat = Guid.NewGuid();
    private readonly Guid milky = Guid.NewGuid();

    private ProductLotStockGuard Guard() => new(stock);

    private HarvestLot Lot(bool split = true) => new()
    {
        LotCode = "ZO-05-B2-10-20261126",
        ProductLines = split ? [new HarvestLotProductLine { LineNumber = 1, ProductId = fat, CageCount = 4, Kg = 216m }] : [],
    };

    private void Post(HarvestLot lot, Guid productId, decimal kg, ProductStockMovementKind kind) => stock.Add(new ProductStockMovement
    {
        ProductId = productId, HarvestLotId = lot.Id, LotCode = lot.LotCode, Kind = kind, DocumentId = Guid.NewGuid(), DocumentCode = "X", QuantityKg = kg,
    });

    [Fact]
    public async Task Taking_more_than_the_lot_holds_is_refused_naming_the_lot_and_the_kg_left()
    {
        var lot = Lot();
        Post(lot, fat, 216m, ProductStockMovementKind.Harvest);

        var refused = await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 500m)], [], CancellationToken.None);

        Assert.NotNull(refused);
        Assert.Equal(MessageCodes.Sale25, refused!.Message.Code);
        Assert.Contains("ZO-05-B2-10-20261126", refused.Message.Text);
        Assert.Contains("216", refused.Message.Text);
    }

    [Fact]
    public async Task Two_lines_on_the_same_lot_count_together()
    {
        var lot = Lot();
        Post(lot, fat, 216m, ProductStockMovementKind.Harvest);

        Assert.NotNull(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 150m), new ProductLotTake(fat, lot, 100m)], [], CancellationToken.None));
        Assert.Null(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 116m), new ProductLotTake(fat, lot, 100m)], [], CancellationToken.None));
    }

    [Fact]
    public async Task What_earlier_sales_took_is_no_longer_available()
    {
        var lot = Lot();
        Post(lot, fat, 216m, ProductStockMovementKind.Harvest);
        Post(lot, fat, -200m, ProductStockMovementKind.Sale);

        Assert.NotNull(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 16.001m)], [], CancellationToken.None));
        Assert.Null(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 16m)], [], CancellationToken.None));
    }

    [Fact]
    public async Task An_edit_may_take_again_what_the_same_document_gives_back()
    {
        var lot = Lot();
        Post(lot, fat, 216m, ProductStockMovementKind.Harvest);
        Post(lot, fat, -200m, ProductStockMovementKind.Sale);

        Assert.Null(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 216m)], [(fat, lot.Id, 200m)], CancellationToken.None));
        Assert.NotNull(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 217m)], [(fat, lot.Id, 200m)], CancellationToken.None));
    }

    [Fact]
    public async Task A_lot_oversold_before_the_rule_can_still_have_a_document_kept_or_lowered()
    {
        var lot = Lot();
        Post(lot, fat, 216m, ProductStockMovementKind.Harvest);
        Post(lot, fat, -500m, ProductStockMovementKind.Sale);

        Assert.Null(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 400m)], [(fat, lot.Id, 500m)], CancellationToken.None));
        Assert.Null(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 500m)], [(fat, lot.Id, 500m)], CancellationToken.None));
        Assert.NotNull(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, lot, 1m)], [], CancellationToken.None));
    }

    [Fact]
    public async Task A_lot_recorded_before_products_or_a_product_not_on_the_lot_is_not_checked_here()
    {
        var old = Lot(split: false);
        var lot = Lot();

        Assert.Null(await Guard().EnsureAvailableAsync([new ProductLotTake(fat, old, 999m), new ProductLotTake(milky, lot, 999m)], [], CancellationToken.None));
    }
}
