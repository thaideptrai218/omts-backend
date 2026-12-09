using OMTS.Application.Features.Sales.Debts;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>The statement follows what happened first within a day, and each invoice knows which payments covered it.</summary>
public class CustomerStatementOrderAndCoverageTests
{
    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 9);

    private static DateTimeOffset At(int hour, int minute) => new(Day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(7));

    private static CustomerLedgerInvoice Invoice(string code, decimal total, int hour, int minute) =>
        new(Customer, Guid.NewGuid(), code, At(hour, minute), Day, total, false);

    private static CustomerLedgerPayment Payment(
        string code, decimal amount, int hour, int minute, CustomerPaymentKind kind = CustomerPaymentKind.Payment, IReadOnlyList<CustomerLedgerAllocation>? parts = null,
        Guid? invoiceId = null) =>
        new(Customer, Guid.NewGuid(), code, kind, Day, amount, CustomerPaymentMethod.Cash, invoiceId, null, StatusIds.CustomerPayment.Completed, PaidAt: At(hour, minute), Allocations: parts);

    [Fact]
    public void A_return_and_a_refund_of_the_same_day_come_after_the_payments_that_happened_before_them()
    {
        var invoice = Invoice("HD000006", 4_950_000m, 15, 25);
        var advance = Payment("PT000013", 500_000m, 15, 21);
        var cash = Payment("PT000014", 1_000_000m, 15, 25);
        var debtPaid = Payment("PT000015", 1_000_000m, 15, 25);
        var refund = Payment("PT000016", 2_500_000m, 15, 27, CustomerPaymentKind.PaidBack);
        var giveBack = new CustomerLedgerReturn(Customer, Guid.NewGuid(), "TL000003", invoice.Id, invoice.Code, Day, 4_950_000m, false, null, null, At(15, 26));

        var lines = CustomerStatementLedger.Build([invoice], [refund, debtPaid, cash, advance], Day, Day, returns: [giveBack]);

        Assert.Equal(["PT000013", "HD000006", "PT000014", "PT000015", "TL000003", "PT000016"], lines.Entries.Select(e => e.Code).ToList());
        Assert.Equal([-500_000m, 4_450_000m, 3_450_000m, 2_450_000m, -2_500_000m, 0m], lines.Entries.Select(e => e.DebtAfter).ToList());
        Assert.Equal(At(15, 26), lines.Entries.Single(e => e.Kind == CustomerStatementEntryKind.Return).At);
    }

    [Fact]
    public void Within_one_minute_an_invoice_comes_before_its_payment_and_a_return_before_its_refund()
    {
        var invoice = new CustomerLedgerInvoice(Customer, Guid.NewGuid(), "HD000010", At(17, 5).AddSeconds(40), Day, 4_950_000m, false);
        var debtPaid = Payment("PT000024", 1_000_000m, 17, 5);
        var refund = Payment("PT000025", 2_500_000m, 17, 9, CustomerPaymentKind.PaidBack) with { PaidAt = At(17, 9).AddMilliseconds(10) };
        var giveBack = new CustomerLedgerReturn(Customer, Guid.NewGuid(), "TL000004", invoice.Id, invoice.Code, Day, 4_950_000m, false, null, null, At(17, 9).AddMilliseconds(30));

        var lines = CustomerStatementLedger.Build([invoice], [refund, debtPaid], Day, Day, returns: [giveBack]);

        Assert.Equal(["HD000010", "PT000024", "TL000004", "PT000025"], lines.Entries.Select(e => e.Code).ToList());
        Assert.Equal([4_950_000m, 3_950_000m, -1_000_000m, 1_500_000m], lines.Entries.Select(e => e.DebtAfter).ToList());
    }

    [Fact]
    public void A_payment_that_names_an_invoice_and_the_pool_that_pays_the_oldest_each_show_their_part()
    {
        var oldest = Invoice("HD000007", 7_474_500m, 9, 0);
        var other = Invoice("HD000009", 2_425_500m, 10, 0);
        var named = Payment("PT000018", 3_000_000m, 11, 0, parts: [new CustomerLedgerAllocation(oldest.Id, 574_500m), new CustomerLedgerAllocation(other.Id, 2_425_500m)]);
        var unnamed = Payment("PT000019", 1_000_000m, 12, 0);

        var allocation = CustomerDebtAllocator.Allocate([oldest, other], [unnamed, named], Day);

        var onOldest = allocation.InvoiceCoverage.Where(c => c.InvoiceId == oldest.Id).ToDictionary(c => c.PaymentCode, c => c.Amount);
        Assert.Equal(new Dictionary<string, decimal> { ["PT000018"] = 574_500m, ["PT000019"] = 1_000_000m }, onOldest);
        Assert.Equal([("PT000018", 2_425_500m)], allocation.InvoiceCoverage.Where(c => c.InvoiceId == other.Id).Select(c => (c.PaymentCode, c.Amount)).ToList());
        Assert.Equal(5_900_000m, allocation.UnpaidOf(oldest.Id));
    }

    [Fact]
    public void Money_paid_back_is_taken_from_the_oldest_pool_money_before_it_covers_an_invoice()
    {
        var invoice = Invoice("HD000001", 1_000_000m, 9, 0);
        var first = Payment("PT000001", 600_000m, 10, 0);
        var second = Payment("PT000002", 600_000m, 11, 0);
        var back = Payment("PT000003", 400_000m, 12, 0, CustomerPaymentKind.PaidBack);

        var allocation = CustomerDebtAllocator.Allocate([invoice], [first, second, back], Day);

        Assert.Equal([("PT000001", 200_000m), ("PT000002", 600_000m)], allocation.InvoiceCoverage.Select(c => (c.PaymentCode, c.Amount)).ToList());
        Assert.Equal(200_000m, allocation.UnpaidOf(invoice.Id));
    }
}
