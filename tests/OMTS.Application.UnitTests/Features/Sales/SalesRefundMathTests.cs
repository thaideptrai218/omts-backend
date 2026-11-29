using OMTS.Application.Features.Sales.Debts;
using OMTS.Application.Features.Sales.PriceAdjustments;
using OMTS.Application.Features.Sales.Refunds;
using OMTS.Application.Features.Sales.Returns;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using static OMTS.Application.UnitTests.Features.Sales.CustomerDebtAllocatorTests;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>
/// The money of a sales return and of a claim price cut: it is taken off what the customer owes first, and only the rest is paid back, so an unpaid invoice gives a debt reduction and a fully paid one a refund.
/// The split is checked against the allocation of the debt too, so the debt that is shown after the voucher is the debt that is left.
/// </summary>
public class SalesRefundMathTests
{
    private static readonly DateOnly Today = new(2026, 11, 8);

    [Theory]
    // an unpaid invoice: all of it is debt, nothing is paid back
    [InlineData(1_000_000, 1_000_000, 0, 1_000_000, 0)]
    // a fully paid invoice and no other debt: all of it is paid back
    [InlineData(1_000_000, 0, 0, 0, 1_000_000)]
    // half paid: the unpaid half is debt, the paid half is paid back
    [InlineData(1_000_000, 500_000, 0, 500_000, 500_000)]
    // paid, but the customer owes 300,000 on other invoices: the money pays that first
    [InlineData(1_000_000, 300_000, 0, 300_000, 700_000)]
    // the customer owes more than the value: the debt takes all of it
    [InlineData(1_000_000, 5_000_000, 0, 1_000_000, 0)]
    // money already owed back to the customer is not debt to offset: all of the value is paid back
    [InlineData(1_000_000, -200_000, 0, 0, 1_000_000)]
    // the paid money goes back to the advance of the open order of the invoice: it stays the money of the customer, not paid back
    [InlineData(1_000_000, 0, 1_000_000, 1_000_000, 0)]
    [InlineData(1_000_000, 0, 400_000, 400_000, 600_000)]
    // nothing to share
    [InlineData(0, 0, 0, 0, 0)]
    public void The_debt_takes_the_money_first_and_the_rest_is_paid_back(int money, int owed, int keptOnAdvance, int debtPart, int refundPart)
    {
        var split = SalesRefundMath.Split(money, owed, keptOnAdvance);

        Assert.Equal((debtPart, refundPart), (split.DebtPart, split.RefundPart));
        Assert.Equal(money, split.Total);
    }

    [Fact]
    public void A_negative_amount_shares_nothing()
    {
        var split = SalesRefundMath.Split(-5m, 100m);

        Assert.Equal((0m, 0m), (split.DebtPart, split.RefundPart));
    }

    [Theory]
    [InlineData(1_000_000, 0)] // unpaid
    [InlineData(0, 0)] // fully paid
    [InlineData(400_000, 0)] // partly paid
    [InlineData(0, 250_000)] // fully paid and 250,000 owed on another invoice
    public void The_debt_left_after_the_return_and_its_voucher_is_what_the_split_says(int paidOnInvoice, int otherDebt)
    {
        var total = 1_000_000m;
        var invoice = Invoice("HD000002", 3, total);
        var others = otherDebt > 0 ? [Invoice("HD000001", 9, otherDebt)] : Array.Empty<CustomerLedgerInvoice>();
        var payments = paidOnInvoice < total ? [Payment(total - paidOnInvoice, invoice)] : Array.Empty<CustomerLedgerPayment>();
        CustomerLedgerInvoice[] before = [.. others, invoice];
        // The customer paid what the invoice did not leave unpaid.
        var debtBefore = CustomerDebtAllocator.Allocate(before, payments, Today).Debt;
        var split = SalesRefundMath.Split(total, debtBefore);

        var voucher = split.RefundPart > 0 ? new[] { Payment(split.RefundPart, kind: CustomerPaymentKind.PaidBack) } : [];
        var after = CustomerDebtAllocator.Allocate([.. others, invoice with { ReturnValue = total }], [.. payments, .. voucher], Today);

        Assert.Equal(SalesRefundMath.DebtAfter(debtBefore, total, split.RefundPart), after.Debt);
        Assert.Equal(debtBefore - split.DebtPart, after.Debt);
        // Nothing is owed back once the voucher is paid, unless the customer was owed money before.
        Assert.True(after.Debt >= 0m);
    }

    [Fact]
    public void A_walk_in_invoice_attached_to_a_profile_counts_for_it_before_the_split()
    {
        // The profile owes 100,000; the walk-in invoice of 600,000 was paid in cash in full. Once attached it adds 600,000 and its payment takes 600,000 off.
        var owed = 100_000m + 600_000m - 600_000m;

        var split = SalesRefundMath.Split(600_000m, owed);

        Assert.Equal((100_000m, 500_000m), (split.DebtPart, split.RefundPart));
    }

    [Fact]
    public void A_price_cut_comes_off_the_invoice_total_and_is_taken_off_the_debt_before_anything_is_paid_back()
    {
        var invoice = new SalesInvoice { Subtotal = 1_000_000m, VatTotal = 100_000m, DiscountAmount = 50_000m, OtherCharges = 20_000m, PriceCutTotal = 30_000m, Total = 1_040_000m };

        var cut = SalesPriceAdjustmentRules.AfterCut(invoice, 140_000m);
        var split = SalesRefundMath.Split(140_000m, debtApartFromReserved: 90_000m);

        Assert.Equal((170_000m, 900_000m), cut);
        Assert.Equal((90_000m, 50_000m), (split.DebtPart, split.RefundPart));
    }
}
