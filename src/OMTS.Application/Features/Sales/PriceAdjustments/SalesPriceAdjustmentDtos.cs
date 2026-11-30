using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.Refunds;

namespace OMTS.Application.Features.Sales.PriceAdjustments;

/// <summary>
/// The price cut that carries out an accepted offer of a quality claim (CLAIM-02, SALE-07). Owner only.
/// </summary>
/// <param name="ClaimId">The claim: Accepted, with the offer <c>PriceCutWholeInvoice</c>. The invoice is the one of the claim.</param>
/// <param name="Amount">Whole VND, above 0 and at most the invoice total; left out, the amount of the offer. It must be the amount the trader accepted.</param>
/// <param name="Reason">Required.</param>
/// <param name="RowVersion">The row version of the claim as shown.</param>
/// <param name="Refund">How the part that the customer debt cannot take is paid back; needed only when the preview shows a <c>refundPart</c> above 0, and ignored otherwise.</param>
public sealed record CreateSalesPriceAdjustmentRequest(Guid? ClaimId, decimal? Amount, string? Reason, string? RowVersion, SalesRefundInput? Refund = null);

/// <summary>Owner only: the reason is required; <paramref name="RowVersion"/> is the one shown.</summary>
public sealed record CancelSalesPriceAdjustmentRequest(string? Reason, string? RowVersion);

public sealed record SalesPriceAdjustmentCustomerRef(Guid Id, string Code, string Name);

/// <param name="Amount">What was taken off the invoice total.</param>
/// <param name="DebtPart">The part taken off what the customer owed.</param>
/// <param name="RefundPart">The part paid back with the payment voucher; 0 when none.</param>
/// <param name="VoucherId">The payment voucher of the refund, while it stands; null when nothing was paid back or it was cancelled.</param>
/// <param name="InvoiceTotal">The invoice total now: with the cut taken off while the adjustment stands.</param>
/// <param name="CanCancel">The caller is the Cooperative Owner and the adjustment stands.</param>
public sealed record SalesPriceAdjustmentView(
    Guid Id, string Code, Guid ClaimId, string ClaimCode, Guid InvoiceId, string InvoiceCode, SalesInvoiceOrderRef? SalesOrder, SalesPriceAdjustmentCustomerRef Customer, string ZoneCode,
    DateOnly AdjustmentDate, string Reason, decimal Amount, decimal DebtPart, decimal RefundPart, Guid? VoucherId, string? VoucherCode, decimal InvoiceTotal, bool Cancelled,
    DateTimeOffset? CancelledAt, string? CancelReason, bool CanCancel, string RowVersion, string? Message = null, string? MessageCode = null);

/// <param name="DebtAfter">The customer debt after the cut and the voucher of its refund.</param>
/// <param name="OwedBack">The money owed back after it, 0 when none.</param>
public sealed record SalesPriceAdjustmentSaved(SalesPriceAdjustmentView Adjustment, decimal DebtAfter, decimal OwedBack, string Message, string MessageCode);

/// <summary>What the price cut will do, before it is saved: its split, so the screen asks for <c>refund.method</c> only when <paramref name="RefundPart"/> is above 0.</summary>
/// <param name="Amount">The amount asked about: the one given, else the offer of the claim.</param>
/// <param name="CustomerDebt">The customer debt now.</param>
/// <param name="DebtAfter">The customer debt after the cut and the voucher of its refund.</param>
public sealed record SalesPriceAdjustmentPreview(
    Guid ClaimId, string ClaimCode, Guid InvoiceId, string InvoiceCode, decimal InvoiceTotal, decimal? OfferAmount, decimal Amount, decimal CustomerDebt, decimal DebtPart, decimal RefundPart,
    decimal DebtAfter, decimal OwedBackAfter, string ClaimRowVersion);
