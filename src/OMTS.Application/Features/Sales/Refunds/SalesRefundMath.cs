namespace OMTS.Application.Features.Sales.Refunds;

/// <summary>How the money of a sales return or a price adjustment is shared: what lowers the debt of the customer, and what is paid back.</summary>
/// <param name="DebtPart">Taken off what the customer owes (also the part that returns to the advance of an open order, which stays the money of the customer).</param>
/// <param name="RefundPart">Paid back with a payment voucher; 0 when the debt takes all of it.</param>
public sealed record SalesRefundSplit(decimal DebtPart, decimal RefundPart)
{
    public decimal Total => DebtPart + RefundPart;

    /// <summary>
    /// Nothing paid back now (BF-05.1, decision of 01/12/2026): the whole value lowers the debt, and what goes below zero is money the cooperative owes the customer, which the Accountant pays back
    /// or keeps for the next invoices (DEBT-02.3).
    /// </summary>
    public SalesRefundSplit KeptOwedBack() => new(Total, 0m);
}

/// <summary>
/// The money rule of a return and a price cut: the value is taken off the customer debt first, up to what the customer owes at that moment, and only the rest is paid back. What the customer owes
/// includes the unpaid part of the invoice itself, so an unpaid invoice is taken off the debt and a fully paid invoice gives a refund. Pure, so it is unit tested and every screen gives one answer.
/// </summary>
public static class SalesRefundMath
{
    /// <param name="money">The value of the return, or the amount of the price cut: whole VND, 0 or more.</param>
    /// <param name="debtApartFromReserved">What the customer owes now, apart from the advances held for open orders (below 0: the cooperative owes the customer); with the invoice counted.</param>
    /// <param name="keptOnOrderAdvance">The part of the money that goes back to the advance of the open order of the invoice: still money of the customer held for the order, so it is not paid back.</param>
    public static SalesRefundSplit Split(decimal money, decimal debtApartFromReserved, decimal keptOnOrderAdvance = 0m)
    {
        money = Math.Max(0m, money);
        var refund = Math.Clamp(money - Math.Max(0m, keptOnOrderAdvance) - Math.Max(0m, debtApartFromReserved), 0m, money);
        return new SalesRefundSplit(money - refund, refund);
    }

    /// <summary>The customer debt after the money is taken off and the refund paid back (BR-DEBT-02): the money lowers it, the voucher puts the refund back, so only the debt part is left off it.</summary>
    public static decimal DebtAfter(decimal debtBefore, decimal money, decimal refundPart) => debtBefore - money + refundPart;
}
