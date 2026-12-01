using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.QualityClaims;

/// <summary>CLAIM-01 step 2: the description; the photos come as files.</summary>
/// <param name="OtherFilePart">The request held a file part with another name than the photos.</param>
public sealed record SubmitQualityClaim(string? Description, bool OtherFilePart = false);

/// <summary>
/// CLAIM-02.0: the Owner accepts the claim, with a note if needed; also the Owner's answer to a price cut the trader asked for (BF-05.1). <paramref name="Offer"/> is optional: none leaves the
/// trader to choose a return or ask for a price cut, one is a suggestion the trader may accept as it stands. <paramref name="PriceCutAmount"/> is the amount of a price cut (its own field, PM answer
/// 12/11): required, above 0, at most the invoice total and whole VND when the offer is <c>PriceCutWholeInvoice</c>; it must be empty otherwise.
/// </summary>
public sealed record AcceptQualityClaim(QualityClaimOffer? Offer, string? Note, string? RowVersion, decimal? PriceCutAmount = null);

/// <summary>The trader accepts or declines the offer, or chooses a return; the note is optional.</summary>
public sealed record AnswerQualityClaimOffer(string? Note);

/// <summary>BF-05.1: the trader asks for a price cut of the whole invoice: <paramref name="Amount"/> above 0, at most the invoice total, whole VND; the note is optional.</summary>
public sealed record ProposeQualityClaimPriceCut(decimal? Amount, string? Note);

/// <summary>BF-05.1: the Owner agrees to the price cut the trader asked for; the note is optional.</summary>
public sealed record ApproveQualityClaimPriceCut(string? Note, string? RowVersion);

/// <summary>One move of the exchange after the acceptance (BF-05.1), in order.</summary>
/// <param name="ByTrader">The trader made it; otherwise the Cooperative Owner.</param>
/// <param name="Offer">The offer the move put forward or agreed to; null when the Owner left the choice to the trader.</param>
/// <param name="Amount">The amount of a price cut.</param>
public sealed record QualityClaimRoundView(int SortOrder, QualityClaimStep Step, bool ByTrader, QualityClaimOffer? Offer, decimal? Amount, string? Note, DateTimeOffset At);

/// <summary>CLAIM-02.1: the note gives the reason.</summary>
public sealed record RejectQualityClaim(string? Note, string? RowVersion);

public sealed record QualityClaimCustomerView(Guid Id, string Name, string? PhoneNumber);

/// <param name="SalesOrderId">The order the invoice was made from; staff only, null for an invoice without one.</param>
/// <param name="SalesOrderCode">The code of that order (<c>salesOrderCode</c>); staff only.</param>
public sealed record QualityClaimInvoiceRef(Guid Id, string Code, Guid? SalesOrderId = null, string? SalesOrderCode = null);

/// <summary>A row of the list: the claim, its invoice, and for staff the profile. The photos are in the detail.</summary>
public sealed record QualityClaimRow(
    Guid Id, string Code, DateTimeOffset SentAt, int StatusId, string Status, string Description, int PhotoCount, QualityClaimOffer? Offer, decimal? OfferAmount,
    QualityClaimInvoiceRef Invoice, QualityClaimCustomerView? Customer);

/// <summary>A page of claims with MSG-GEN-11 or MSG-GEN-10 when it is empty.</summary>
/// <param name="Counts">Staff only: how many claims of the zones the caller views stand in each status, whatever the filter of the list; <c>awaitingResponse</c> is the badge.</param>
public sealed record QualityClaimsPage(
    IReadOnlyList<QualityClaimRow> Items, int Page, int PageSize, int Total, string? Message, string? MessageCode, QualityClaimCounts? Counts = null);

/// <summary>A link that works for an hour, as on the provenance page; the photos are private (BR-CLAIM-01).</summary>
public sealed record QualityClaimPhotoView(int SortOrder, string Url);

public sealed record QualityClaimResponseView(string? Note, DateTimeOffset RespondedAt);

/// <summary>The answer of the trader to the offer: when, and the note they gave.</summary>
public sealed record QualityClaimAnswerView(string? Note, DateTimeOffset AnsweredAt);

/// <param name="LotId">Staff only: the harvest lot the line was sold from, for the investigation of the claim.</param>
/// <param name="RaftId">Staff only: the raft of that lot.</param>
/// <param name="RaftCode">Staff only: the code of that raft.</param>
public sealed record QualityClaimInvoiceLineView(string ProductName, string LotCode, decimal Kg, decimal? UnitPrice, decimal? Amount, Guid? LotId = null, Guid? RaftId = null, string? RaftCode = null);

public sealed record QualityClaimPriceCutView(DateOnly CutDate, decimal Amount, string Reason);

/// <summary>What CLAIM-02 step 1 shows of the invoice: its lines, harvest lots, kg, amounts, status and any price cut. Data-entry corrections join it with SALE-07.</summary>
public sealed record QualityClaimInvoiceView(
    Guid Id, string Code, DateOnly InvoiceDate, Guid ZoneId, string ZoneName, int StatusId, string Status, decimal Subtotal, decimal Discount, decimal OtherCharges,
    decimal PriceCutTotal, decimal Total, IReadOnlyList<QualityClaimInvoiceLineView> Lines, IReadOnlyList<QualityClaimPriceCutView> PriceCuts, decimal VatTotal = 0m,
    Guid? SalesOrderId = null, string? SalesOrderCode = null);

/// <summary>One SMS or Zalo OA sending of the response, with its delivery status (BR-CLAIM-02, GFR-06).</summary>
public sealed record QualityClaimSendingView(string Channel, string? PhoneNumber, int? DeliveryStatusId, string? DeliveryStatus, DateTimeOffset? DeliveryStatusAt);

/// <summary>A claim as staff read it (SCR-CLAIM-02). <paramref name="RowVersion"/> goes back with the response.</summary>
/// <param name="Message">MSG-GEN-05 in the answer to a response (CLAIM-02 step 5); null when the claim is only read.</param>
/// <param name="MessageCode">The code of <paramref name="Message"/>.</param>
/// <param name="Resolution">The sales return or price adjustment that carried the accepted offer out (code, amount, debt part, refund part, voucher code); null until the claim is Resolved.</param>
/// <param name="Rounds">The moves after the acceptance, in order (BF-05.1).</param>
public sealed record QualityClaimView(
    Guid Id, string Code, DateTimeOffset SentAt, int StatusId, string Status, string Description, IReadOnlyList<QualityClaimPhotoView> Photos, QualityClaimOffer? Offer, decimal? OfferAmount,
    QualityClaimResponseView? Response, QualityClaimAnswerView? Answer, QualityClaimCustomerView Customer, QualityClaimInvoiceView Invoice, IReadOnlyList<QualityClaimSendingView> Sendings, string RowVersion,
    string? Message = null, string? MessageCode = null, QualityClaimResolutionRow? Resolution = null, IReadOnlyList<QualityClaimRoundView>? Rounds = null);

/// <summary>A claim as its trader reads it: no profile or zone data, no prices, no sendings, no row version; with the moves after the acceptance (<paramref name="Rounds"/>).</summary>
public sealed record TraderQualityClaimView(
    Guid Id, string Code, DateTimeOffset SentAt, int StatusId, string Status, string Description, IReadOnlyList<QualityClaimPhotoView> Photos, QualityClaimOffer? Offer, decimal? OfferAmount,
    QualityClaimResponseView? Response, QualityClaimAnswerView? Answer, QualityClaimInvoiceRef Invoice, DateOnly InvoiceDate, decimal InvoiceTotal, IReadOnlyList<QualityClaimInvoiceLineView> Lines,
    IReadOnlyList<QualityClaimRoundView>? Rounds = null);

/// <summary>A sent claim with MSG-GEN-05 (CLAIM-01 step 5).</summary>
public sealed record QualityClaimSaved(TraderQualityClaimView Claim, string Message, string MessageCode);
