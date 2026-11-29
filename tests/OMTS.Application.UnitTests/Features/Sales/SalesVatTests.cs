using OMTS.Application.Features.Purchasing;
using OMTS.Application.Features.Sales;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>Output VAT on sales: the price is without VAT, each line has the rate it took, the VAT of a line is rounded half up to the dong, and a document is the goods plus the VAT.</summary>
public class SalesVatTests
{
    public static TheoryData<decimal, decimal?, decimal> LineVatVectors => new()
    {
        { 1_000_000m, 8m, 80_000m },
        { 12_345m, 8m, 988m }, // 987.6
        { 12_343m, 8m, 987m }, // 987.44
        { 6_250m, 8m, 500m },
        { 1_250m, 10m, 125m },
        { 5m, 10m, 1m }, // 0.5 rounds up, where rounding to even gives 0
        { 15m, 10m, 2m }, // 1.5
        { 25m, 10m, 3m }, // 2.5 rounds up, where rounding to even gives 2
        { 4m, 10m, 0m }, // 0.4
        { 3_000_000m, 0m, 0m },
        { 3_000_000m, null, 0m }, // KCT
        { 0m, 10m, 0m },
    };

    [Theory]
    [MemberData(nameof(LineVatVectors))]
    public void The_VAT_of_a_line_is_its_amount_times_the_percent_rounded_half_up_to_the_dong(decimal amount, decimal? percent, decimal expected) =>
        Assert.Equal(expected, SalesVat.LineVat(amount, percent));

    [Fact]
    public void The_VAT_of_a_document_is_the_sum_of_the_rounded_VAT_of_its_lines_and_never_the_rounded_VAT_of_the_sum()
    {
        // Three lines of 5 at 10%: each is 0.5, so 1 each; the VAT of the sum, 15 at 10% = 1.5, would be 2.
        var lines = new[] { 5m, 5m, 5m }.Select(a => SalesVat.LineVat(a, 10m)).ToList();

        Assert.Equal(3m, SalesVat.Total(lines));
        Assert.Equal(2m, SalesVat.LineVat(15m, 10m));
    }

    [Fact]
    public void A_line_amount_and_its_VAT_chain_as_the_screens_read_them()
    {
        // 12.345 kg at 30,001 is 370,362; at 8% its VAT is 29,628.96, so 29,629, and the line is worth 399,991.
        var amount = InvoiceMoney.LineAmount(12.345m, 30_001m);
        var vat = SalesVat.LineVat(amount, 8m);

        Assert.Equal((370_362m, 29_629m), (amount, vat));
        Assert.Equal(399_991m, InvoiceMoney.Total(amount, 0m, 0m, vatTotal: vat));
    }

    [Fact]
    public void An_invoice_total_is_the_goods_plus_the_VAT_less_the_discount_and_the_price_cuts_plus_the_other_charges()
    {
        var total = InvoiceMoney.Total(subtotal: 10_000_000m, discount: 200_000m, otherCharges: 50_000m, priceCuts: 500_000m, vatTotal: 800_000m);

        Assert.Equal(10_000_000m + 800_000m - 200_000m + 50_000m - 500_000m, total);
        Assert.Equal(6_000_000m, InvoiceMoney.Total(6_000_000m, 0m, 0m)); // KCT: the total is the goods, as before
    }

    [Fact]
    public void An_order_total_is_the_goods_plus_the_VAT_less_the_discount_and_the_discount_never_passes_the_goods()
    {
        Assert.Equal(10_800_000m - 300_000m, SalesOrderRules.Total(10_000_000m, 300_000m, 800_000m));
        Assert.Equal(10_000_000m, SalesOrderRules.Total(10_000_000m, 0m));
        Assert.True(SalesOrderRules.DiscountFits(10_000_000m, 10_000_000m));
        Assert.False(SalesOrderRules.DiscountFits(10_000_000m, 10_000_001m));
    }

    [Fact]
    public void The_totals_of_a_document_fit_the_columns_with_the_VAT_in_them()
    {
        Assert.True(InvoiceMoney.TotalsFit(1_000m, 1_080m, vatTotal: 80m));
        Assert.False(InvoiceMoney.TotalsFit(1_000m, 1_080m, vatTotal: 1_000_000_000_000_000_000m));
    }

    // ---- the rate of a line ----

    private static readonly IReadOnlyDictionary<Guid, Domain.Entities.Purchasing.VatRate> Rates = VatKit.Catalogue();

    [Fact]
    public void A_new_line_takes_the_rate_of_its_product_and_KCT_when_the_product_rate_left_the_list()
    {
        var eight = SalesVat.ForLine(null, null, null, VatRateIds.Eight, Rates)!;
        var gone = SalesVat.ForLine(null, null, null, Guid.NewGuid(), Rates)!;

        Assert.Equal((VatRateIds.Eight, "8%", 8m), (eight.RateId, eight.Name, eight.Percent));
        Assert.Equal((VatRateIds.Kct, "KCT", (decimal?)null), (gone.RateId, gone.Name, gone.Percent));
    }

    [Fact]
    public void A_line_that_delivers_an_order_line_takes_the_rate_of_that_line_before_the_rate_of_the_product()
    {
        var inherited = new VatSnapshot(VatRateIds.Five, "5%", 5m);

        var line = SalesVat.ForLine(null, null, inherited, VatRateIds.Ten, Rates)!;

        Assert.Equal(inherited, line);
    }

    [Fact]
    public void A_rate_sent_is_the_rate_of_the_line_and_takes_the_percent_the_rate_has_now()
    {
        var kept = new VatSnapshot(VatRateIds.Eight, "8%", 8m);

        var other = SalesVat.ForLine(VatRateIds.Ten, kept, null, VatRateIds.Kct, Rates)!;
        var none = SalesVat.ForLine(VatRateIds.Kct, kept, null, VatRateIds.Ten, Rates)!;

        Assert.Equal((VatRateIds.Ten, 10m), (other.RateId, other.Percent));
        Assert.Equal((VatRateIds.Kct, (decimal?)null), (none.RateId, none.Percent));
    }

    [Fact]
    public void The_screen_sending_back_the_rate_it_read_keeps_the_percent_the_line_took_even_when_the_rate_was_edited_or_put_out_of_use_since()
    {
        var catalogue = VatKit.Catalogue();
        var kept = new VatSnapshot(VatRateIds.Eight, "8%", 8m);
        VatKit.Edit(catalogue, VatRateIds.Eight, "8%", 10m);
        catalogue[VatRateIds.Eight].IsActive = false;

        var sameAsKept = SalesVat.ForLine(VatRateIds.Eight, kept, null, VatRateIds.Kct, catalogue)!;
        var sameAsOrderLine = SalesVat.ForLine(VatRateIds.Eight, null, kept, VatRateIds.Kct, catalogue)!;

        Assert.Equal(8m, sameAsKept.Percent);
        Assert.Equal(8m, sameAsOrderLine.Percent);
    }

    [Fact]
    public void A_rate_that_is_unknown_or_out_of_use_is_refused_for_a_line_that_did_not_have_it()
    {
        var catalogue = VatKit.Catalogue();
        catalogue[VatRateIds.Five].IsActive = false;

        Assert.Null(SalesVat.ForLine(Guid.NewGuid(), null, null, VatRateIds.Kct, catalogue));
        Assert.Null(SalesVat.ForLine(VatRateIds.Five, null, null, VatRateIds.Kct, catalogue));
    }

    [Fact]
    public void A_line_kept_without_a_rate_sent_keeps_its_snapshot_so_an_edit_does_not_retax_it()
    {
        var kept = new VatSnapshot(VatRateIds.Kct, "KCT", null);

        var line = SalesVat.ForLine(null, kept, new VatSnapshot(VatRateIds.Ten, "10%", 10m), VatRateIds.Eight, Rates)!;

        Assert.Equal(kept, line);
    }

    [Fact]
    public void The_sales_default_is_the_active_rate_that_has_the_mark_and_KCT_when_none_has()
    {
        var catalogue = VatKit.Catalogue();
        Assert.Equal(VatRateIds.Kct, SalesVat.DefaultRate(catalogue).Id);

        catalogue[VatRateIds.Kct].IsSalesDefault = false;
        catalogue[VatRateIds.Eight].IsSalesDefault = true;
        Assert.Equal(VatRateIds.Eight, SalesVat.DefaultRate(catalogue).Id);

        catalogue[VatRateIds.Eight].IsActive = false;
        Assert.Equal(VatRateIds.Kct, SalesVat.DefaultRate(catalogue).Id);
    }

    [Fact]
    public void A_line_applies_its_snapshot_to_an_order_line_and_an_invoice_line()
    {
        var snapshot = new VatSnapshot(VatRateIds.Eight, "8%", 8m);
        var orderLine = new SalesOrderLine();
        var invoiceLine = new SalesInvoiceLine();

        snapshot.ApplyTo(orderLine);
        snapshot.ApplyTo(invoiceLine);

        Assert.Equal(snapshot, VatSnapshot.Of(orderLine));
        Assert.Equal(snapshot, VatSnapshot.Of(invoiceLine));
    }
}
