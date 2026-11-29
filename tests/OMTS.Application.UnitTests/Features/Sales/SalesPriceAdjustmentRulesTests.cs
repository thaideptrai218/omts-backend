using OMTS.Application.Features.Sales.PriceAdjustments;
using OMTS.Application.Features.Sales.Returns;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>The price cut of a quality claim: the amount the trader accepted, the totals of the invoice with the cut on and off; and the default outcome of a sales return.</summary>
public class SalesPriceAdjustmentRulesTests
{
    private static SalesInvoice Invoice() => new() { Subtotal = 1_000_000m, VatTotal = 100_000m, DiscountAmount = 50_000m, OtherCharges = 20_000m, PriceCutTotal = 30_000m, Total = 1_040_000m };

    [Theory]
    [InlineData(null, 200_000, 1_040_000, 200_000)] // left out: the amount of the offer
    [InlineData(200_000, 200_000, 1_040_000, 200_000)]
    [InlineData(200_000, 200_000, 200_000, 200_000)] // up to the invoice total
    [InlineData(150_000, 200_000, 1_040_000, null)] // not the amount the trader accepted
    [InlineData(200_000, 200_000, 199_999, null)] // above the invoice total
    [InlineData(0, 0, 1_040_000, null)]
    [InlineData(-5, -5, 1_040_000, null)]
    [InlineData(null, null, 1_040_000, null)] // no offer amount: not a price cut
    public void The_amount_is_the_one_the_trader_accepted_and_at_most_the_invoice_total(int? requested, int? offer, int total, int? expected)
    {
        Assert.Equal(expected, SalesPriceAdjustmentRules.ValidAmount(requested, offer, total) is { } amount ? (int)amount : null);
    }

    [Fact]
    public void The_amount_is_whole_dong()
    {
        Assert.Null(SalesPriceAdjustmentRules.ValidAmount(100.5m, 100.5m, 1_000m));
    }

    [Fact]
    public void The_cut_adds_to_the_price_cuts_and_lowers_the_total()
    {
        var (cuts, total) = SalesPriceAdjustmentRules.AfterCut(Invoice(), 140_000m);

        Assert.Equal((170_000m, 900_000m), (cuts, total));
    }

    [Fact]
    public void Cancelling_the_cut_gives_the_invoice_its_earlier_totals_back()
    {
        var invoice = Invoice();
        var (cuts, total) = SalesPriceAdjustmentRules.AfterCut(invoice, 140_000m);
        (invoice.PriceCutTotal, invoice.Total) = (cuts, total);

        var restored = SalesPriceAdjustmentRules.AfterCutCancelled(invoice, 140_000m);

        Assert.Equal((30_000m, 1_040_000m), restored);
    }

    [Fact]
    public void Cancelling_the_cut_keeps_what_an_edit_changed_meanwhile()
    {
        var invoice = Invoice();
        var (cuts, total) = SalesPriceAdjustmentRules.AfterCut(invoice, 140_000m);
        (invoice.PriceCutTotal, invoice.Total) = (cuts, total);
        // The Owner raised the other charges by 10,000 while the cut stood.
        invoice.OtherCharges += 10_000m;
        invoice.Total += 10_000m;

        var restored = SalesPriceAdjustmentRules.AfterCutCancelled(invoice, 140_000m);

        Assert.Equal((30_000m, 1_050_000m), restored);
    }

    [Fact]
    public void Cancelling_a_cut_larger_than_the_cuts_left_leaves_none()
    {
        var invoice = new SalesInvoice { Subtotal = 100_000m, PriceCutTotal = 0m, Total = 100_000m };

        Assert.Equal((0m, 100_000m), SalesPriceAdjustmentRules.AfterCutCancelled(invoice, 40_000m));
    }

    [Fact]
    public void A_line_without_an_outcome_takes_the_default_of_the_request_and_a_line_with_one_keeps_it()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        IReadOnlyList<SalesReturnLineEntry?> lines = [new(a, null), new(b, SalesReturnOutcome.BackForSale)];

        var resolved = SalesReturnRules.WithDefaultOutcome(lines, SalesReturnDefaults.Outcome)!;

        Assert.Equal([SalesReturnOutcome.ThrownAway, SalesReturnOutcome.BackForSale], resolved.Select(l => l!.Outcome));
        Assert.Same(lines, SalesReturnRules.WithDefaultOutcome(lines, null));
        Assert.Null(SalesReturnRules.WithDefaultOutcome(null, SalesReturnOutcome.ThrownAway));
    }

    [Fact]
    public void The_owner_leans_to_throwing_the_oysters_away()
    {
        Assert.Equal(SalesReturnOutcome.ThrownAway, SalesReturnDefaults.Outcome);
    }
}
