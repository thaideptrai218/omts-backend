using OMTS.Application.Features.Sales.Requests.Dtos;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// SALE-01 step 2: one product, how many whole cages (decision of 08/11/2026), the price per kg, the pickup date and an optional note. A retry of a send
/// carries the same <paramref name="ClientOperationId"/> and answers the request already saved instead of a second one.
/// </summary>
/// <param name="PricePerKg">The price of one kg of oysters the trader offers, whole VND (owner decisions of 29/11/2026). Left out, it is the sale price per kg of the product.</param>
public sealed record PlacePurchaseRequest(Guid? ProductId, int? RequestedCages, DateOnly? PickupDate, string? Note, Guid? ClientOperationId = null, decimal? PricePerKg = null);

/// <summary>
/// The Owner proposes other terms (owner decisions of 29/11/2026), also once the harvest is planned: as many or fewer cages than the terms, a price per kg of oysters
/// in whole VND, and a pickup date not before today nor before the work day of the harvest planned (left out, the date of the terms). At least one of the three differs
/// from the terms. The trader then agrees, sends other terms back, or refuses.
/// </summary>
public sealed record ProposePurchaseRequest(int? Cages, decimal? PricePerKg, string? Note, string? RowVersion, DateOnly? PickupDate = null);

/// <summary>The trader agrees to a proposal, or refuses it with an optional reason (the request is then cancelled).</summary>
public sealed record AnswerPurchaseRequestProposal(string? Reason, string? RowVersion);

/// <summary>
/// The trader answers a proposal with other terms (owner decisions of 29/11/2026): whole cages, a price per kg in whole VND and a pickup date not before today nor
/// before the work day of the harvest planned, at least one of them other than the proposal; an optional note. They replace the terms and the Owner answers again.
/// </summary>
public sealed record CounterPurchaseRequestProposal(int? Cages, decimal? PricePerKg, DateOnly? PickupDate, string? Note, string? RowVersion);

/// <summary>The terms the Owner proposed (owner decisions of 29/11/2026); <paramref name="AgreedAt"/> once the trader agreed. Cleared when the trader sends other terms back.</summary>
public sealed record PurchaseRequestProposalView(int Cages, decimal PricePerKg, DateOnly PickupDate, string? Note, DateTimeOffset ProposedAt, DateTimeOffset? AgreedAt);

/// <summary>The trader's last answer to a proposal with other terms, which are the terms of the request now (owner decisions of 29/11/2026).</summary>
public sealed record PurchaseRequestCounterView(string? Note, DateTimeOffset CounteredAt);

/// <summary>
/// The entries of SALE-01 that the Cooperative Owner records for a customer who orders by phone or in person (OMTS-223), with the profile
/// chosen and the price per kg agreed on the phone. A retry carries the same <paramref name="ClientOperationId"/>, as a trader's send does.
/// </summary>
public sealed record PlaceCustomerPurchaseRequest(
    Guid? CustomerId, Guid? ProductId, int? RequestedCages, DateOnly? PickupDate, string? Note, Guid? ClientOperationId = null, decimal? PricePerKg = null);

/// <summary>A request the Owner recorded for a customer, with MSG-GEN-05. <paramref name="Replayed"/> when a retry answered the request already saved.</summary>
public sealed record PurchaseRequestRecorded(PurchaseRequestView Request, string Message, string MessageCode, bool Replayed = false);

/// <summary>SALE-02 step 3: a reason, optional for the trader and required of the Owner cancelling a request the Owner recorded.</summary>
public sealed record CancelPurchaseRequest(string? Reason, string? RowVersion);

/// <summary>
/// SALE-03.0 step 4: the Owner may lower the cages and change the date, and chooses whether the trader may pay later. The cages are at most
/// the agreed ones (those of an agreed proposal, else those asked). The cages and the date are those of the staffing plan, whose staff must
/// all have agreed first (decision of 31/10/2026).
/// </summary>
/// <param name="HarvestLotIds">Owner decision of 22/12/2026: the weighed lots the request is sold from, so that no harvest is planned for it. Read only while the request has no harvest planned.</param>
public sealed record AcceptPurchaseRequest(
    int? AcceptedCages, DateOnly? PickupDate, bool? PayLaterAgreed, string? Note, string? RowVersion, IReadOnlyList<Guid>? HarvestLotIds = null);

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
/// <param name="PricePerKg">The trader's price per kg of oysters; null on a request sent before 29/11/2026.</param>
/// <param name="Estimate">The estimated kg and amount of the cages the request is for now (owner decision of 29/11/2026).</param>
/// <param name="AgreedPickupDate">The pickup date the request is for now: that of an agreed proposal, else the trader's. The date the Owner accepted is in <paramref name="Response"/>.</param>
/// <param name="Counter">The trader's last answer to a proposal with other terms; null when none.</param>
/// <param name="AgreedCages">The cages the request is for now: those of an agreed proposal, else those asked.</param>
/// <param name="AgreedPricePerKg">The price per kg the request is for now: that of an agreed proposal, else the trader's.</param>
/// <param name="PlacedByCooperative">The Cooperative Owner recorded it for a customer outside the app (OMTS-223).</param>
/// <param name="CanCancel">The Owner may cancel it for the customer: recorded by the Owner, still cancellable and not Fulfilled.</param>
/// <param name="WorkPlan">The harvest work day plan made for the request (owner decision of 29/11/2026); the request is accepted once it is staffed.</param>
public sealed record PurchaseRequestView(
    Guid Id, PurchaseRequestCustomerView Customer, Guid ProductId, string ProductName, int RequestedCages, DateOnly PickupDate, string? Note, DateTimeOffset SentAt,
    int StatusId, string Status, bool Fulfilled, PurchaseRequestResponseView? Response, string? CancelReason, DateTimeOffset? CancelledAt,
    IReadOnlyList<PurchaseRequestSendingView> Sendings, string RowVersion, Guid? SalesOrderId = null, string? SalesOrderCode = null,
    string Code = "", PurchaseStaffingView? Staffing = null, DateTimeOffset? HarvestCompletedAt = null,
    decimal? PricePerKg = null, PurchaseRequestProposalView? Proposal = null, int AgreedCages = 0, decimal? AgreedPricePerKg = null,
    bool PlacedByCooperative = false, bool CanCancel = false, PurchaseRequestWorkPlanView? WorkPlan = null, PurchaseRequestEstimateView? Estimate = null,
    DateOnly? AgreedPickupDate = null, PurchaseRequestCounterView? Counter = null);

/// <summary>
/// What the cages of a request come to (owner decision of 29/11/2026): <paramref name="KgPerCage"/> is the estimated kg of one cage (the factor of the Lồng unit of the product,
/// else the average kg of a cage of the cooperative), <paramref name="Kg"/> those of the cages accepted, else agreed, and <paramref name="Amount"/> the kg at the agreed price
/// per kg, whole VND; null without a price. Only an estimate: the kg sold are weighed at the port.
/// </summary>
public sealed record PurchaseRequestEstimateView(decimal KgPerCage, decimal Kg, decimal? Amount);

/// <summary>The harvest work day plan of a request: <paramref name="Staffed"/> once it has enough people (Ready or later), when the Owner may accept the request.</summary>
public sealed record PurchaseRequestWorkPlanView(Guid Id, string Code, WorkDayPlanStatus Status, DateOnly WorkDate, int RequiredPeople, bool Staffed);

/// <summary>A request as its trader sees it (SCR-SALE-01): no other customer's data, no internal field; its own price and the Owner's proposal.</summary>
/// <param name="HarvestCompletedAt">When the Cooperative Owner marked the harvest done (decision of 11/11/2026).</param>
/// <param name="CanAnswerProposal">The Owner proposed other terms that the trader has not answered yet.</param>
/// <param name="PlacedByCooperative">The Cooperative Owner recorded it for the trader, who ordered by phone or in person (OMTS-223).</param>
/// <param name="Estimate">The estimated kg and amount of the cages the request is for now.</param>
/// <param name="AgreedPickupDate">The pickup date the request is for now: that of an agreed proposal, else the trader's.</param>
/// <param name="Counter">The trader's last answer to a proposal with other terms; null when none.</param>
/// <param name="EarliestPickupDate">The first pickup date the trader may send back: the work day the harvest is planned on; null when it is not planned (then today).</param>
public sealed record TraderPurchaseRequestView(
    Guid Id, Guid ProductId, string ProductName, int RequestedCages, DateOnly PickupDate, string? Note, DateTimeOffset SentAt,
    int StatusId, string Status, bool Fulfilled, bool CanCancel, PurchaseRequestResponseView? Response, string? CancelReason, DateTimeOffset? CancelledAt, string RowVersion,
    string Code = "", DateTimeOffset? HarvestCompletedAt = null, string? SalesOrderCode = null,
    decimal? PricePerKg = null, PurchaseRequestProposalView? Proposal = null, bool CanAnswerProposal = false, int AgreedCages = 0, decimal? AgreedPricePerKg = null,
    bool PlacedByCooperative = false, PurchaseRequestEstimateView? Estimate = null, DateOnly? AgreedPickupDate = null, PurchaseRequestCounterView? Counter = null,
    DateOnly? EarliestPickupDate = null);

/// <summary>A sent request with MSG-GEN-05 (SALE-01 step 5). <paramref name="Replayed"/> when a retry answered the request already saved.</summary>
public sealed record PurchaseRequestSaved(TraderPurchaseRequestView Request, string Message, string MessageCode, bool Replayed = false);

/// <summary>
/// My purchases (SALE-10), the requests part; the invoices join it with SALE-10. <paramref name="Message"/> is MSG-GEN-11 when
/// the profile has nothing yet.
/// </summary>
public sealed record MyPurchases(IReadOnlyList<TraderPurchaseRequestView> Requests, int Page, int PageSize, int Total, string? Message, string? MessageCode);
