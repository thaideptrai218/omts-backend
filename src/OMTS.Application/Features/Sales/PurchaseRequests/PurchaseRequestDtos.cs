using OMTS.Application.Features.Sales.Requests.Dtos;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// SALE-01 step 2: one product, how many whole cages (decision of 08/11/2026), the pickup date and an optional note. A retry of a send
/// carries the same <paramref name="ClientOperationId"/> and answers the request already saved instead of a second one.
/// </summary>
/// <param name="PricePerCage">The price of one cage the trader offers, whole VND (owner decision of 29/11/2026). Left out, it is the sale price of the Lồng unit of the product.</param>
public sealed record PlacePurchaseRequest(Guid? ProductId, int? RequestedCages, DateOnly? PickupDate, string? Note, Guid? ClientOperationId = null, decimal? PricePerCage = null);

/// <summary>
/// The Owner proposes other terms before planning the harvest (owner decision of 29/11/2026): as many or fewer cages than asked, and a
/// price per cage in whole VND. At least one of the two differs from the trader's. The trader then agrees or refuses.
/// </summary>
public sealed record ProposePurchaseRequest(int? Cages, decimal? PricePerCage, string? Note, string? RowVersion);

/// <summary>The trader agrees to a proposal, or refuses it with an optional reason (the request is then cancelled).</summary>
public sealed record AnswerPurchaseRequestProposal(string? Reason, string? RowVersion);

/// <summary>The terms the Owner proposed (owner decision of 29/11/2026); <paramref name="AgreedAt"/> once the trader agreed.</summary>
public sealed record PurchaseRequestProposalView(int Cages, decimal PricePerCage, string? Note, DateTimeOffset ProposedAt, DateTimeOffset? AgreedAt);

/// <summary>SALE-02 step 3: an optional reason.</summary>
public sealed record CancelPurchaseRequest(string? Reason, string? RowVersion);

/// <summary>
/// SALE-03.0 step 4: the Owner may lower the cages and change the date, and chooses whether the trader may pay later. The cages are at most
/// the agreed ones (those of an agreed proposal, else those asked). The cages and the date are those of the staffing plan, whose staff must
/// all have agreed first (decision of 31/10/2026).
/// </summary>
public sealed record AcceptPurchaseRequest(int? AcceptedCages, DateOnly? PickupDate, bool? PayLaterAgreed, string? Note, string? RowVersion);

/// <summary>SALE-03.1: the note gives the reason.</summary>
public sealed record DeclinePurchaseRequest(string? Note, string? RowVersion);

/// <summary>The response of the Owner (SALE-10.1): the cages, date and agreement are empty when Declined.</summary>
public sealed record PurchaseRequestResponseView(int? AcceptedCages, DateOnly? PickupDate, bool? PayLaterAgreed, string? Note, DateTimeOffset RespondedAt);

/// <summary>The profile of a request, as the Owner decides with it (SCR-SALE-02). The debt is 0 until invoices exist.</summary>
public sealed record PurchaseRequestCustomerView(Guid Id, string Name, string? PhoneNumber, decimal CurrentDebt, string? Code = null);

/// <summary>One SMS or Zalo OA sending of the response, kept with its delivery status (BR-SALE-09).</summary>
public sealed record PurchaseRequestSendingView(string Channel, string? PhoneNumber, int? DeliveryStatusId, string? DeliveryStatus, DateTimeOffset? DeliveryStatusAt);

/// <summary>A request as staff see it (SCR-SALE-02).</summary>
/// <param name="Status">"Fulfilled" while <paramref name="Fulfilled"/> is true, with <paramref name="StatusId"/> still Accepted; "Ordered" once the Owner made an order from it.</param>
/// <param name="SalesOrderId">The order made from the request (a request placed in the Mini App has one at once, a Draft); <paramref name="SalesOrderCode"/> is its code (DH000123).</param>
/// <param name="Code">The code the request is named by on the screens, in the harvest and at the port.</param>
/// <param name="Staffing">The staffing plan the Owner sends before accepting (decision of 31/10/2026); null before it.</param>
/// <param name="HarvestCompletedAt">When the Cooperative Owner marked the harvest done, on a request that carries the mark (the routes that set it are gone).</param>
/// <param name="PricePerCage">The trader's price per cage; null on a request sent before 29/11/2026.</param>
/// <param name="AgreedCages">The cages the request is for now: those of an agreed proposal, else those asked.</param>
/// <param name="AgreedPricePerCage">The price per cage the request is for now: that of an agreed proposal, else the trader's.</param>
public sealed record PurchaseRequestView(
    Guid Id, PurchaseRequestCustomerView Customer, Guid ProductId, string ProductName, int RequestedCages, DateOnly PickupDate, string? Note, DateTimeOffset SentAt,
    int StatusId, string Status, bool Fulfilled, PurchaseRequestResponseView? Response, string? CancelReason, DateTimeOffset? CancelledAt,
    IReadOnlyList<PurchaseRequestSendingView> Sendings, string RowVersion, Guid? SalesOrderId = null, string? SalesOrderCode = null,
    string Code = "", PurchaseStaffingView? Staffing = null, DateTimeOffset? HarvestCompletedAt = null,
    decimal? PricePerCage = null, PurchaseRequestProposalView? Proposal = null, int AgreedCages = 0, decimal? AgreedPricePerCage = null);

/// <summary>A request as its trader sees it (SCR-SALE-01): no other customer's data, no internal field; its own price and the Owner's proposal.</summary>
/// <param name="HarvestCompletedAt">When the Cooperative Owner marked the harvest done (decision of 11/11/2026).</param>
/// <param name="CanAnswerProposal">The Owner proposed other terms that the trader has not answered yet.</param>
public sealed record TraderPurchaseRequestView(
    Guid Id, Guid ProductId, string ProductName, int RequestedCages, DateOnly PickupDate, string? Note, DateTimeOffset SentAt,
    int StatusId, string Status, bool Fulfilled, bool CanCancel, PurchaseRequestResponseView? Response, string? CancelReason, DateTimeOffset? CancelledAt, string RowVersion,
    string Code = "", DateTimeOffset? HarvestCompletedAt = null, string? SalesOrderCode = null,
    decimal? PricePerCage = null, PurchaseRequestProposalView? Proposal = null, bool CanAnswerProposal = false, int AgreedCages = 0, decimal? AgreedPricePerCage = null);

/// <summary>A sent request with MSG-GEN-05 (SALE-01 step 5). <paramref name="Replayed"/> when a retry answered the request already saved.</summary>
public sealed record PurchaseRequestSaved(TraderPurchaseRequestView Request, string Message, string MessageCode, bool Replayed = false);

/// <summary>
/// My purchases (SALE-10), the requests part; the invoices join it with SALE-10. <paramref name="Message"/> is MSG-GEN-11 when
/// the profile has nothing yet.
/// </summary>
public sealed record MyPurchases(IReadOnlyList<TraderPurchaseRequestView> Requests, int Page, int PageSize, int Total, string? Message, string? MessageCode);
