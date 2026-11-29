using System.Linq.Expressions;
using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Sales;

/// <summary>
/// The price cut that carries out an accepted offer of a quality claim: a credit note on the whole invoice. Saving it takes <see cref="Amount"/> off the invoice total (a
/// <see cref="SalesInvoicePriceCut"/> is added), so the customer debt falls by it; what the customer cannot absorb as debt is paid back with a payment voucher (<see cref="RefundPart"/>). It is never
/// edited: the Cooperative Owner cancels one recorded by mistake, with a reason, and the cut, the debt and the voucher are all reversed.
/// </summary>
public class SalesPriceAdjustment : AuditableEntity
{
    /// <summary>The one rule of "stands" (not cancelled), for queries and rows loaded in memory.</summary>
    public static readonly Expression<Func<SalesPriceAdjustment, bool>> Standing = a => a.CancelledAt == null;

    private static readonly Func<SalesPriceAdjustment, bool> StandingNow = Standing.Compile();

    public bool IsStanding => StandingNow(this);

    /// <summary>GG000123: one cooperative-wide sequence, never given twice.</summary>
    public string Code { get; set; } = string.Empty;

    public Guid ClaimId { get; set; }
    public QualityClaim Claim { get; set; } = null!;

    public Guid InvoiceId { get; set; }
    public SalesInvoice Invoice { get; set; } = null!;

    /// <summary>The profile of the invoice when the adjustment was recorded.</summary>
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;

    /// <summary>The business date (UTC+7) it was recorded.</summary>
    public DateOnly AdjustmentDate { get; set; }

    public string Reason { get; set; } = string.Empty;

    /// <summary>Whole VND, above 0 and at most the invoice total at the time; the amount the trader accepted.</summary>
    public decimal Amount { get; set; }

    /// <summary>The part of <see cref="Amount"/> taken off what the customer owed; <see cref="Amount"/> less <see cref="RefundPart"/>.</summary>
    public decimal DebtPart { get; set; }

    /// <summary>The part paid back with a payment voucher (a <see cref="CustomerPayment"/> of kind PaidBack naming this adjustment); 0 when none.</summary>
    public decimal RefundPart { get; set; }

    public Guid RecordedByAccountId { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledByAccountId { get; set; }
    public string? CancelReason { get; set; }
}
