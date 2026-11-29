using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.PriceAdjustments;

/// <summary>The price adjustment of a quality claim as pure rules: its amount, and the totals of the invoice with the cut on and off.</summary>
public static class SalesPriceAdjustmentRules
{
    public const string RecordType = nameof(SalesPriceAdjustment);
    public const string ObjectName = "Price adjustment";

    /// <summary>
    /// The amount to save, or null when it is invalid: whole VND above 0, at most the invoice total, and the amount the trader accepted (<paramref name="offerAmount"/>); left out, the offer. A claim whose offer
    /// has no amount is not a price cut and never reaches here.
    /// </summary>
    public static decimal? ValidAmount(decimal? requested, decimal? offerAmount, decimal invoiceTotal)
    {
        var amount = requested ?? offerAmount;
        return amount is > 0m && InvoiceMoney.IsWholeAmount(amount) && amount <= invoiceTotal && amount == offerAmount ? amount : null;
    }

    /// <summary>The cuts and the total of the invoice once <paramref name="amount"/> is cut: BR-SALE-06, never below 0 (the amount was checked against the total).</summary>
    public static (decimal PriceCutTotal, decimal Total) AfterCut(SalesInvoice invoice, decimal amount)
    {
        var priceCuts = invoice.PriceCutTotal + amount;
        return (priceCuts, InvoiceMoney.Total(invoice.Subtotal, invoice.DiscountAmount, invoice.OtherCharges, priceCuts, invoice.VatTotal));
    }

    /// <summary>The cuts and the total of the invoice once the cut of <paramref name="amount"/> is taken away again: the total is worked out from the invoice as it is now, so an edit made meanwhile is kept.</summary>
    public static (decimal PriceCutTotal, decimal Total) AfterCutCancelled(SalesInvoice invoice, decimal amount)
    {
        var priceCuts = Math.Max(0m, invoice.PriceCutTotal - amount);
        return (priceCuts, InvoiceMoney.Total(invoice.Subtotal, invoice.DiscountAmount, invoice.OtherCharges, priceCuts, invoice.VatTotal));
    }
}
