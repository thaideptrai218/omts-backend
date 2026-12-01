using OMTS.Application.Features.Authorization.Models;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Common.Interfaces.Persistence;

/// <summary>One SMS or Zalo OA sending of the response to a claim (BR-CLAIM-02, GFR-06).</summary>
public sealed record QualityClaimSending(NotificationChannel Channel, string? PhoneNumber, int? DeliveryStatusId, DateTimeOffset? DeliveryStatusAt);

/// <summary>How many claims of the zones the caller may view stand in each status: the badge of the claim list (<see cref="AwaitingResponse"/> is the one waiting for the Owner).</summary>
/// <param name="PriceCutRequested">Price cuts the trader asked for, waiting for the Owner (BF-05.1).</param>
public sealed record QualityClaimCounts(int Total, int AwaitingResponse, int OfferMade, int Accepted, int Resolved, int OfferDeclined, int Rejected, int PriceCutRequested = 0);

/// <summary>How an accepted claim was carried out: the sales return or the price adjustment that stands for it, with its money split and the payment voucher of the refund.</summary>
/// <param name="Kind"><c>Return</c> or <c>PriceAdjustment</c>.</param>
public sealed record QualityClaimResolutionRow(
    string Kind, Guid Id, string Code, decimal Amount, decimal DebtPart, decimal RefundPart, Guid? VoucherId, string? VoucherCode, DateTimeOffset RecordedAt);

public interface IQualityClaimRepository
{
    void Add(QualityClaim claim);

    /// <summary>Whether the invoice has an open claim (BR-CLAIM-01): Awaiting response, or still in the exchange that follows the acceptance (Offer made, Price cut requested).</summary>
    Task<bool> HasAwaitingAsync(Guid invoiceId, CancellationToken cancellationToken);

    /// <summary>A move of the exchange after the acceptance (BF-05.1), added to the caller's save.</summary>
    void AddRound(QualityClaimRound round);

    /// <summary>The claim Awaiting response of the invoice, tracked; at most one (BR-CLAIM-01).</summary>
    Task<QualityClaim?> GetAwaitingForUpdateAsync(Guid invoiceId, CancellationToken cancellationToken);

    /// <summary>The claim with its customer profile and invoice, tracked, to respond to it.</summary>
    Task<QualityClaim?> GetForEditAsync(Guid claimId, CancellationToken cancellationToken);

    /// <summary>The claims of the invoice, newest first, read only: what the Sales return screen shows (CLAIM-03 step 1).</summary>
    Task<IReadOnlyList<QualityClaim>> ListOfInvoiceAsync(Guid invoiceId, CancellationToken cancellationToken);

    /// <summary>The claim with what its detail shows (photos, profile, invoice lines), read-only.</summary>
    Task<QualityClaim?> GetDetailAsync(Guid claimId, CancellationToken cancellationToken);

    /// <summary>One page of the claims of invoices in these zones: Awaiting response first, then newest first (SCR-CLAIM-02).</summary>
    Task<(IReadOnlyList<QualityClaim> Items, int Total)> SearchAsync(PermittedZones zones, int? statusId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>One page of the claims of a profile, newest first (the trader's list).</summary>
    Task<(IReadOnlyList<QualityClaim> Items, int Total)> ListOfCustomerAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>The claims of the zones in each status, whatever the status filter of the list.</summary>
    Task<QualityClaimCounts> CountsAsync(PermittedZones zones, CancellationToken cancellationToken);

    /// <summary>The return or price adjustment of the claim that is not cancelled (a claim has at most one); null while the claim is not resolved.</summary>
    Task<QualityClaimResolutionRow?> GetResolutionAsync(Guid claimId, CancellationToken cancellationToken);

    /// <summary>The sendings kept for this claim, oldest first.</summary>
    Task<IReadOnlyList<QualityClaimSending>> ListSendingsAsync(Guid claimId, CancellationToken cancellationToken);
}
