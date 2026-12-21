using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>A purchase request accepted from weighed lots with kg left, instead of a new harvest.</summary>
public class PurchaseRequestLotStockTests
{
    private static readonly Guid Oyster = Guid.NewGuid();

    [Fact]
    public void Lots_that_together_hold_the_kg_are_taken()
    {
        var (a, b) = (Lot("A", Oyster, 1200m), Lot("B", Oyster, 1000m));

        Assert.Equal(["A", "B"], PurchaseRequestLotStock.Check([a, b], Oyster, [a.Id, b.Id, a.Id], 2200m).Value);
    }

    [Fact]
    public void Kg_short_of_the_cages_are_refused()
    {
        var lot = Lot("A", Oyster, 2199m);

        Assert.False(PurchaseRequestLotStock.Check([lot], Oyster, [lot.Id], 2200m).IsSuccess);
    }

    [Fact]
    public void A_lot_not_for_sale_reserved_for_others_or_of_another_product_is_refused()
    {
        var (good, reserved, other) = (Lot("A", Oyster, 5000m), Lot("B", Oyster, 0m), Lot("C", Guid.NewGuid(), 5000m));

        foreach (var bad in new[] { Guid.NewGuid(), reserved.Id, other.Id })
        {
            Assert.False(PurchaseRequestLotStock.Check([good, reserved, other], Oyster, [good.Id, bad], 100m).IsSuccess);
        }
    }

    [Theory]
    [InlineData(StatusIds.PurchaseRequest.AwaitingResponse, true)]
    [InlineData(StatusIds.PurchaseRequest.AwaitingTraderAgreement, true)]
    [InlineData(StatusIds.PurchaseRequest.Accepted, false)]
    [InlineData(StatusIds.PurchaseRequest.Declined, false)]
    [InlineData(StatusIds.PurchaseRequest.Cancelled, false)]
    public void The_invoice_of_the_order_answers_only_a_request_still_open(int status, bool answers) => Assert.Equal(answers, SalesOrderRules.InvoiceOrdersRequest(status));

    private static HarvestLotForSale Lot(string code, Guid productId, decimal freeKg) => new(
        Guid.NewGuid(), code, Guid.NewGuid(), "B01", Guid.NewGuid(), "VVD", "Vân Đồn", new DateOnly(2026, 12, 22), 5000m, StatusIds.HarvestLot.Open, "Open", HarvestLotOriginState.NotPublished, null,
        [new HarvestLotProductStock(productId, "SP", "Hàu", 5000m, 5000m, freeKg)]);
}
