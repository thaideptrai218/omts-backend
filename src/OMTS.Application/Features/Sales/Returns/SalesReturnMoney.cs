using OMTS.Application.Features.Sales.Debts;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.Refunds;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.Returns;

/// <summary>What a sales return does to the money of a customer before it is saved: how its value is shared and the debt left (BR-DEBT-02).</summary>
/// <param name="Split">The debt part and the refund part of the value.</param>
/// <param name="DebtBefore">The customer debt before the return (for a walk-in invoice: before it is attached to the profile).</param>
/// <param name="DebtAfter">The customer debt once the return and its refund voucher are saved; below 0 only for money owed back that was there before.</param>
public sealed record SalesReturnMoneyPlan(SalesRefundSplit Split, decimal DebtBefore, decimal DebtAfter)
{
    /// <summary>The plan when nothing is paid back now: the refund part stays owed back, so the debt after it is that much lower (BF-05.1).</summary>
    public SalesReturnMoneyPlan KeptOwedBack() => this with { Split = Split.KeptOwedBack(), DebtAfter = DebtAfter - Split.RefundPart };
}

/// <summary>
/// The money of a return (CLAIM-03, BR-CLAIM-03): the whole invoice total is taken off the customer debt first, up to what the customer owes at that moment, and the rest is paid back (<see cref="SalesRefundMath"/>).
/// A walk-in invoice takes the profile chosen: the invoice and its payments then count for it, and the return nets the invoice out (BR-DEBT-02). Money that the invoice holds of the advance of an open order stays on
/// the order and is not paid back.
/// </summary>
public sealed class SalesReturnMoney(CustomerDebtReader debts, SalesInvoiceAdvanceTrimmer trimmer)
{
    /// <param name="invoice">Tracked with its payments.</param>
    /// <param name="customer">The profile of the invoice, or the one chosen for a walk-in invoice.</param>
    /// <param name="forWrite">The write path reads the whole ledger, as the payments do; the preview reads the same answer the cheaper way.</param>
    public async Task<SalesReturnMoneyPlan> PlanAsync(SalesInvoice invoice, Customer customer, bool forWrite, CancellationToken cancellationToken)
    {
        var reading = forWrite ? await debts.AllocationAsync(customer.Id, cancellationToken) : await debts.SnapshotAsync(customer.Id, cancellationToken);
        var walkIn = invoice.CustomerId is null;
        var paid = SalesInvoiceChangeMoney.PaidOf(invoice.Payments);

        // A walk-in invoice counts for the profile once it is attached: its total adds, its own payments take off.
        var owed = walkIn ? SalesInvoiceChangeMoney.AfterComingIn(reading.DebtApartFromReserved, invoice.Total, paid) : reading.DebtApartFromReserved;
        var keptOnAdvance = walkIn ? 0m : (await trimmer.PlanAsync(invoice, 0m, cancellationToken)).ReservedGain;
        var split = SalesRefundMath.Split(invoice.Total, owed, keptOnAdvance);
        var debtAfterReturn = walkIn ? SalesInvoiceChangeMoney.AfterWalkInCancelled(reading.Debt, paid) : SalesInvoiceChangeMoney.AfterReturn(reading.Debt, invoice.Total);
        return new SalesReturnMoneyPlan(split, reading.Debt, debtAfterReturn + split.RefundPart);
    }
}
