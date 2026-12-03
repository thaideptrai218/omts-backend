using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>
/// The status of a lot follows its kg only (owner decision of 02/12/2026): an invoice that leaves a weighed lot with no kg closes it, and an edit that gives kg back reopens a lot this invoice closed,
/// whatever the old "sold the whole lot" tick said. A lot closed by hand, by the time limit or by another invoice is never touched.
/// </summary>
public sealed class SalesInvoiceLotSettlementTests
{
    private readonly Guid invoiceId = Guid.NewGuid();

    private static HarvestLot Lot(int statusId, Guid? closedBy = null, HarvestLotCloseReason? reason = null) => new()
    {
        LotCode = "KVOK-555-B01-20261202-3", StatusId = statusId, WeighedKg = 600m, ClosedBySalesInvoiceId = closedBy, CloseReason = reason,
    };

    [Theory]
    [InlineData(StatusIds.HarvestLot.Open)]
    [InlineData(StatusIds.HarvestLot.Reopened)]
    public void A_lot_for_sale_the_invoice_sells_out_closes(int statusId) =>
        Assert.Equal(LotSettlement.Close, SalesInvoiceLotSettler.Decide(Lot(statusId), invoiceId, soldOut: true, givesKgBack: false));

    [Fact]
    public void A_lot_for_sale_with_kg_left_stays_open_even_when_it_is_a_new_lot_of_an_edit() =>
        Assert.Equal(LotSettlement.None, SalesInvoiceLotSettler.Decide(Lot(StatusIds.HarvestLot.Reopened), invoiceId, soldOut: false, givesKgBack: true));

    [Fact]
    public void A_lot_this_invoice_closed_reopens_when_the_edit_gives_kg_back_even_if_it_was_closed_by_the_old_tick() =>
        Assert.Equal(LotSettlement.Reopen, SalesInvoiceLotSettler.Decide(Lot(StatusIds.HarvestLot.Closed, invoiceId, HarvestLotCloseReason.SoldWholeLot), invoiceId, soldOut: false, givesKgBack: true));

    [Fact]
    public void A_lot_another_invoice_closed_is_left_alone() =>
        Assert.Equal(LotSettlement.None, SalesInvoiceLotSettler.Decide(Lot(StatusIds.HarvestLot.Closed, Guid.NewGuid(), HarvestLotCloseReason.SoldWholeLot), invoiceId, soldOut: false, givesKgBack: true));

    [Theory]
    [InlineData(HarvestLotCloseReason.Unsold)]
    [InlineData(HarvestLotCloseReason.Spoiled)]
    [InlineData(HarvestLotCloseReason.TimeLimitReached)]
    public void A_lot_closed_by_hand_or_by_the_time_limit_is_left_alone(HarvestLotCloseReason reason) =>
        Assert.Equal(LotSettlement.None, SalesInvoiceLotSettler.Decide(Lot(StatusIds.HarvestLot.Closed, null, reason), invoiceId, soldOut: false, givesKgBack: true));

    [Fact]
    public void An_edit_that_gives_no_kg_back_never_reopens_even_a_lot_the_old_tick_closed_with_kg_left() =>
        Assert.Equal(LotSettlement.None, SalesInvoiceLotSettler.Decide(Lot(StatusIds.HarvestLot.Closed, invoiceId, HarvestLotCloseReason.SoldWholeLot), invoiceId, soldOut: false, givesKgBack: false));

    [Fact]
    public void A_lot_this_invoice_closed_that_is_still_sold_out_stays_closed() =>
        Assert.Equal(LotSettlement.None, SalesInvoiceLotSettler.Decide(Lot(StatusIds.HarvestLot.Closed, invoiceId, HarvestLotCloseReason.SoldWholeLot), invoiceId, soldOut: true, givesKgBack: false));
}
