using OMTS.Application.Features.Purchasing;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>SALE-05 with output VAT: the price is without VAT, a line takes the rate of its order line (or the one it names, or its product), and the total, the cash and the VietQR amount all include the VAT.</summary>
public class SalesInvoiceVatDecisionsTests
{
    private readonly Product oyster = new() { Name = "Hàu sữa", UnitPrice = 60_000m, SalesVatRateId = VatRateIds.Kct };
    private readonly HarvestLot lot = new() { LotCode = "KV01-B01-20261112" };
    private readonly Customer customer = new() { Name = "Chị Hoa" };
    private readonly Guid unitId = Guid.NewGuid();

    private SalesOrderLine OrderLine(Guid? rateId, string? name, decimal? percent, decimal unitPrice = 50_000m) => new()
    {
        LineNumber = 1, ProductId = oyster.Id, UnitId = unitId, Quantity = 100m, UnitPrice = unitPrice, ListPrice = 60_000m, VatRateId = rateId, VatRateName = name, VatPercent = percent,
    };

    private SalesInvoiceEntries Entries(
        decimal kg, Guid? vatRateId = null, decimal cash = 0m, SalesInvoiceRestPayment rest = SalesInvoiceRestPayment.None, decimal discount = 0m, bool discountDecided = true) =>
        new(null, false, null, Guid.NewGuid(), null, false,
            [new SalesInvoiceLineEntries(1, oyster.Id, lot.Id, kg, null, false, VatRateId: vatRateId)], new HashSet<Guid>(), discount, discountDecided, 0m, cash, rest, null, false);

    private SalesInvoiceFacts Facts(SalesOrderLine? line, bool byOwner = true)
    {
        var order = new SalesOrder { Code = "DH000001", CustomerId = customer.Id, Customer = customer };
        if (line is not null)
        {
            order.Lines.Add(line);
        }

        var unit = new ResolvedUnit(unitId, "SP1-K", "kg", 1m, true, 60_000m);
        return new SalesInvoiceFacts(
            customer, null, new Dictionary<Guid, Product> { [oyster.Id] = oyster }, [lot], Guid.NewGuid(), byOwner, 0m,
            new Dictionary<int, ResolvedLine> { [1] = new ResolvedLine(unit, 0m, line) }, new SalesInvoiceOrderFacts(order, [], new Dictionary<Guid, decimal>(), 0m),
            VatCatalogue: VatKit.Catalogue());
    }

    private static SalesInvoiceFacts With(SalesInvoiceFacts facts, decimal quantity) =>
        facts with { Resolved = new Dictionary<int, ResolvedLine> { [1] = facts.Resolved[1] with { Quantity = quantity } } };

    private static Application.Common.Results.Result<SalesInvoiceDecision> Decide(SalesInvoiceEntries entries, SalesInvoiceFacts facts) =>
        SalesInvoiceDecisions.Decide(entries, With(facts, entries.Lines[0].Kg));

    [Fact]
    public void A_line_delivering_an_order_line_takes_its_rate_and_the_total_is_the_goods_plus_the_VAT()
    {
        // 60 kg at 50,000 = 3,000,000 without VAT; at 8% the VAT is 240,000 and the customer pays 3,240,000.
        var result = Decide(Entries(60m, cash: 3_240_000m), Facts(OrderLine(VatRateIds.Eight, "8%", 8m)));

        var decision = result.Value!;
        var line = Assert.Single(decision.Lines);
        Assert.Equal((3_000_000m, 240_000m), (line.Amount, line.VatAmount));
        Assert.Equal((VatRateIds.Eight, "8%", 8m), (line.Vat.RateId, line.Vat.Name, line.Vat.Percent));
        Assert.Equal((3_000_000m, 240_000m, 3_240_000m), (decision.Subtotal, decision.VatTotal, decision.Total));
        Assert.Equal((3_240_000m, 0m), (decision.Cash.Recorded, decision.Cash.Rest));
    }

    [Fact]
    public void Cash_short_of_the_total_with_VAT_is_refused_even_when_it_covers_the_goods()
    {
        var result = Decide(Entries(60m, cash: 3_000_000m), Facts(OrderLine(VatRateIds.Eight, "8%", 8m)));

        Assert.Equal("MSG-GEN-01", result.Error!.Message.Code);
    }

    [Fact]
    public void The_VietQR_code_is_for_the_rest_of_the_total_with_VAT()
    {
        var result = Decide(Entries(60m, cash: 1_000_000m, rest: SalesInvoiceRestPayment.VietQr), Facts(OrderLine(VatRateIds.Eight, "8%", 8m)));

        Assert.Equal(2_240_000m, result.Value!.VietQrAmount);
        Assert.True(result.Value.AwaitsTransfer);
    }

    [Fact]
    public void A_rate_named_on_the_line_replaces_the_rate_of_the_order_line_and_KCT_has_no_VAT()
    {
        var ten = Decide(Entries(60m, vatRateId: VatRateIds.Ten, cash: 3_300_000m), Facts(OrderLine(VatRateIds.Eight, "8%", 8m))).Value!;
        var kct = Decide(Entries(60m, vatRateId: VatRateIds.Kct, cash: 3_000_000m), Facts(OrderLine(VatRateIds.Eight, "8%", 8m))).Value!;

        Assert.Equal((300_000m, 3_300_000m), (ten.VatTotal, ten.Total));
        Assert.Equal((0m, 3_000_000m), (kct.VatTotal, kct.Total));
        Assert.Equal((VatRateIds.Kct, "KCT", (decimal?)null), (kct.Lines[0].Vat.RateId, kct.Lines[0].Vat.Name, kct.Lines[0].Vat.Percent));
    }

    [Fact]
    public void A_line_outside_the_order_takes_the_rate_of_its_product()
    {
        oyster.SalesVatRateId = VatRateIds.Five;

        var decision = Decide(Entries(40m, cash: 2_520_000m), Facts(line: null)).Value!;

        // 40 kg at the list price of 60,000 = 2,400,000 + 5% = 120,000.
        Assert.Equal((2_400_000m, 120_000m, 2_520_000m), (decision.Subtotal, decision.VatTotal, decision.Total));
        Assert.Equal(VatRateIds.Five, decision.Lines[0].Vat.RateId);
    }

    [Fact]
    public void An_old_order_line_with_no_rate_has_no_VAT_and_the_invoice_total_is_unchanged()
    {
        var decision = Decide(Entries(60m, cash: 3_000_000m), Facts(OrderLine(null, null, null))).Value!;

        Assert.Equal((0m, 3_000_000m), (decision.VatTotal, decision.Total));
    }

    [Fact]
    public void A_rate_that_is_not_in_the_list_or_is_out_of_use_is_refused_naming_the_line()
    {
        var facts = Facts(OrderLine(VatRateIds.Eight, "8%", 8m));
        facts.VatCatalogue![VatRateIds.Five].IsActive = false;

        var unknown = Decide(Entries(60m, vatRateId: Guid.NewGuid()), facts);
        var inactive = Decide(Entries(60m, vatRateId: VatRateIds.Five), facts);

        Assert.Equal("MSG-GEN-01", unknown.Error!.Message.Code);
        Assert.Equal("Line 1 VAT rate", unknown.Error.Details!["field"]);
        Assert.Equal("MSG-GEN-01", inactive.Error!.Message.Code);
    }

    [Fact]
    public void The_discount_is_taken_off_the_total_with_VAT_and_does_not_change_the_VAT()
    {
        var decision = Decide(Entries(60m, discount: 100_000m, cash: 3_140_000m), Facts(OrderLine(VatRateIds.Eight, "8%", 8m))).Value!;

        Assert.Equal((240_000m, 3_140_000m), (decision.VatTotal, decision.Total));
    }

    // ---- a sale waiting for its transfer ----

    [Fact]
    public void A_pending_sale_keeps_the_VAT_of_its_lines_and_reads_back_with_them()
    {
        var facts = Facts(OrderLine(VatRateIds.Eight, "8%", 8m));
        var entries = Entries(60m, cash: 1_000_000m, rest: SalesInvoiceRestPayment.VietQr);
        var decision = Decide(entries, facts).Value!;
        var request = new CreateSalesInvoiceRequest(null, false, null, [], new SalesInvoicePaymentEntry(1_000_000m, SalesInvoiceRestPayment.VietQr));

        var json = PendingSaleSnapshot.Of(request, facts, decision).ToJson();
        var read = PendingSaleSnapshot.Read(new PendingSale { Code = "HD000001", SaleJson = json });

        var line = Assert.Single(read.Lines);
        Assert.Equal((VatRateIds.Eight, "8%", 8m, 240_000m), (line.VatRateId, line.VatRateName, line.VatPercent, line.VatAmount));
        Assert.Equal((3_000_000m, 240_000m, 3_240_000m), (read.Subtotal, read.VatTotal, read.Total));
    }

    [Fact]
    public void A_pending_sale_kept_before_output_VAT_existed_reads_with_no_VAT()
    {
        const string old = """
            {"request":{"customerId":null,"walkInCustomer":false,"zoneId":null,"lines":[],"payment":null},"byOwner":false,
             "lines":[{"lineNumber":1,"unitPrice":50000,"listPrice":60000,"priceSource":"OrderPrice","amount":3000000}],"subtotal":3000000,"total":3000000,"cashRecorded":0}
            """;

        var read = PendingSaleSnapshot.Read(new PendingSale { Code = "HD000002", SaleJson = old });

        var line = Assert.Single(read.Lines);
        Assert.Equal((null, 0m), (line.VatRateId, line.VatAmount));
        Assert.Equal((0m, 3_000_000m), (read.VatTotal, read.Total));
    }
}
