using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Invoices.Dtos;

/// <summary>The trader's own invoice: the lots sold, the money and the QR code, without the staff data of <see cref="SalesInvoiceView"/> (sendings, approvals, commands).</summary>
/// <param name="IsPaid">Null for a Cancelled invoice (<see cref="SalesInvoicePaidState"/>).</param>
/// <param name="UnpaidAmount">What is still to pay; 0 for a Cancelled invoice.</param>
/// <param name="QrUrl">The provenance page of the invoice, null when it has no QR code.</param>
/// <param name="ClaimDeadline">The last day a quality claim can be sent for the invoice.</param>
public sealed record MyInvoiceView(
    Guid Id, string Code, DateTimeOffset InvoicedAt, DateOnly InvoiceDate, string ZoneName, Guid? PurchaseRequestId, string? PurchaseRequestCode, IReadOnlyList<MyInvoiceLineView> Lines,
    decimal TotalKg, decimal Subtotal, decimal VatTotal, decimal Discount, decimal OtherCharges, decimal PriceCutTotal, decimal Total, SalesPaymentTerm PaymentTerm, int StatusId, string Status,
    bool? IsPaid, decimal Covered, decimal UnpaidAmount, IReadOnlyList<MyInvoicePaymentView> Payments, string? QrUrl, DateOnly ClaimDeadline);
