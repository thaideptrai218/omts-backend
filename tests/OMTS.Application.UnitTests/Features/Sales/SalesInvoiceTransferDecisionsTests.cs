using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>
/// "Chuyển khoản" at the port, like the KiotViet sale screen (PM decision of 29/11/2026): the invoice is saved at once and takes the transfers that arrived with its code; nothing waits on the server.
/// A customer may owe what has not arrived yet (the transfer pays the invoice later); a walk-in customer may not.
/// </summary>
public class SalesInvoiceTransferDecisionsTests
{
    private readonly Product milky = new() { Name = "Hàu sữa", UnitPrice = 50_000m };
    private readonly HarvestLot lot = new() { LotCode = "ZO-05-B2-10-20261126" };
    private readonly Customer customer = new() { Name = "Chị Hoa" };

    private SalesInvoiceEntries Entries(decimal kg, decimal cash = 0m) =>
        new(null, false, null, Guid.NewGuid(), null, false, [new SalesInvoiceLineEntries(1, milky.Id, lot.Id, kg, null, false)], new HashSet<Guid>(), 0m, false, 0m, cash,
            SalesInvoiceRestPayment.Transfer, null, false, Code: "HD000005");

    private SalesInvoiceFacts Facts(decimal kg, bool walkIn = false, params decimal[] transfers)
    {
        var unit = new ResolvedUnit(Guid.NewGuid(), "SP1-K", "kg", 1m, true, 50_000m);
        IReadOnlyList<CustomerPayment> received = transfers
            .Select(amount => new CustomerPayment { Kind = CustomerPaymentKind.Payment, Amount = amount, TransferInvoiceCode = "HD000005", StatusId = StatusIds.CustomerPayment.AwaitingConfirmation })
            .ToList();
        return new SalesInvoiceFacts(
            walkIn ? null : customer, null, new Dictionary<Guid, Product> { [milky.Id] = milky }, [lot], Guid.NewGuid(), false, 0m,
            new Dictionary<int, ResolvedLine> { [1] = new(unit, kg, null) }, ReceivedTransfers: received);
    }

    [Fact]
    public void Money_that_arrived_before_the_save_pays_the_invoice_and_nothing_waits()
    {
        var result = SalesInvoiceDecisions.Decide(Entries(100m), Facts(100m, walkIn: true, 5_000_000m));

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.AwaitsTransfer);
        Assert.Equal((5_000_000m, SalesPaymentTerm.PayNow, 0m), (result.Value.Total, result.Value.Term, result.Value.LaterAmount));
    }

    [Fact]
    public void Cash_and_transfers_add_up_to_the_total()
    {
        var result = SalesInvoiceDecisions.Decide(Entries(100m, cash: 1_000_000m), Facts(100m, walkIn: true, 2_500_000m, 1_500_000m));

        Assert.True(result.IsSuccess);
        Assert.Equal(1_000_000m, result.Value!.Cash.Recorded);
    }

    [Fact]
    public void A_walk_in_sale_waits_until_the_money_has_arrived()
    {
        var result = SalesInvoiceDecisions.Decide(Entries(100m), Facts(100m, walkIn: true, 3_000_000m));

        Assert.Equal("MSG-SALE-26", result.Error?.Message.Code);
        Assert.Contains("còn thiếu 2,000,000", result.Error!.Message.Text);
    }

    [Fact]
    public void A_customer_may_save_before_the_money_arrives_and_owes_it_until_the_transfer_pays_the_invoice()
    {
        var result = SalesInvoiceDecisions.Decide(Entries(100m), Facts(100m));

        Assert.True(result.IsSuccess);
        // No Pay later question: the money is on its way with the invoice code, and the bank notification pays the invoice when it arrives.
        Assert.Equal((SalesPaymentTerm.PayNow, 0m), (result.Value!.Term, result.Value.Cash.Recorded));
    }

    [Fact]
    public void A_transfer_sale_names_its_invoice_code_because_it_is_the_transfer_content()
    {
        var request = new CreateSalesInvoiceRequest(
            CustomerId: null, WalkInCustomer: true, ZoneId: null,
            Lines: [new SalesInvoiceLineEntry(Guid.NewGuid(), Guid.NewGuid(), 10m)],
            Payment: new SalesInvoicePaymentEntry(0m, SalesInvoiceRestPayment.Transfer),
            SalesOrderId: Guid.NewGuid());

        var (_, invalid) = SalesInvoiceEntryReader.Read(request);

        Assert.Contains("Code", invalid);
    }
}
