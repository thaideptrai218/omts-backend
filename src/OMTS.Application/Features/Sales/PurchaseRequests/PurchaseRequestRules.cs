using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Common.Validation;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>What the three use cases share: the entries they read (BR-SALE-01, BR-SALE-02) and how a lost race answers.</summary>
internal static class PurchaseRequestRules
{
    public const string RecordType = nameof(PurchaseRequest);
    public const string ObjectName = "Purchase request";
    public const string FulfilledStatus = "Fulfilled";

    /// <summary>A request the trader sent in the app: the Owner declines it rather than cancelling it (OMTS-223).</summary>
    public const string SentInAppStatus = "sent in the app";

    /// <summary>The harvest was marked done (a mark that requests of before 25/11/2026 may carry): the request is closed to changes.</summary>
    public const string HarvestDoneStatus = "marked harvest done";

    // PM default: the SRS gives no limit for the note and the reason.
    public const int MaxTextLength = 1000;

    /// <summary>Whole cages above 0 (decision of 08/11/2026: requests are in cages, the kg of each cage is weighed at the port).</summary>
    public static bool IsCages(int? cages) => cages is > 0;

    /// <summary>A price per kg of oysters (owner decisions of 29/11/2026): whole VND above 0, within what an amount column holds.</summary>
    public static bool IsPricePerKg(decimal? price) => price is > 0m && InvoiceMoney.IsWholeAmount(price);

    /// <summary>The cages the request is for now: the proposed ones once the trader agreed to them, else the cages asked.</summary>
    public static int AgreedCages(PurchaseRequest request) => request.ProposalAgreedAt is not null ? request.ProposedCages!.Value : request.RequestedCages;

    /// <summary>The price per kg the request is for now: the proposed one once the trader agreed to it, else the trader's.</summary>
    public static decimal? AgreedPricePerKg(PurchaseRequest request) => request.ProposalAgreedAt is not null ? request.ProposedPricePerKg : request.PricePerKg;

    /// <summary>The pickup date the request is for now: the proposed one once the trader agreed to it, else the trader's.</summary>
    public static DateOnly AgreedPickup(PurchaseRequest request) => request.ProposalAgreedAt is not null ? request.ProposedPickupDate ?? request.PickupDate : request.PickupDate;

    /// <summary>
    /// The trader agreed to the proposal: its cages, price and date become the terms of the request, so a next proposal or answer starts from them. The proposal is kept
    /// as the last one agreed. A request agreed before 29/11/2026 evening kept the trader's terms beside it; this takes them over too.
    /// </summary>
    public static void TakeAgreedProposal(PurchaseRequest request)
    {
        if (request.ProposalAgreedAt is null)
        {
            return;
        }

        request.RequestedCages = request.ProposedCages!.Value;
        request.PricePerKg = request.ProposedPricePerKg;
        request.PickupDate = request.ProposedPickupDate ?? request.PickupDate;
    }

    /// <summary>
    /// The last day the harvest of the request may be planned on: the date the Owner accepted, else the agreed date, and not after the date of a proposal the trader
    /// has not answered yet, which may become the terms.
    /// </summary>
    public static DateOnly LastHarvestDay(PurchaseRequest request)
    {
        var day = request.AgreedPickupDate ?? AgreedPickup(request);
        return request.StatusId == StatusIds.PurchaseRequest.AwaitingTraderAgreement && request.ProposedPickupDate is { } proposed && proposed < day ? proposed : day;
    }

    /// <summary>The code the screens, the harvest and the port name a request by: the day it is sent and the start of its id.</summary>
    public static string CodeOf(PurchaseRequest request, DateOnly sentOn) => $"YC-{sentOn:yyyyMMdd}-{request.Id.ToString("N")[..12].ToUpperInvariant()}";

    /// <summary>The text without its ends; null when it shows nothing, so a note of invisible characters is no note.</summary>
    public static string? CleanText(string? text) => DisplayNames.Normalize(text).Length == 0 ? null : text!.Trim();

    public static AppError WrongStatus(string status) => AppError.Conflict(UserMessages.WrongStatus(ObjectName, status));

    /// <summary>
    /// The save of a status change. The loser of a race gets the status that won when it forbids the action (MSG-GEN-09,
    /// SALE-02.0.E1, SALE-03.0.E1), otherwise the conflict goes on to the handler as 409 MSG06, read again. Null when saved.
    /// </summary>
    /// <param name="statusName">The name to show of the status that won.</param>
    public static async Task<AppError?> SaveAsync(
        IUnitOfWork unitOfWork, PurchaseRequest request, Func<int, bool> allowsAction, Func<PurchaseRequest, Task<string>> statusName, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (ConcurrencyConflictException)
        {
            await unitOfWork.ReloadAsync(request, cancellationToken);
            if (allowsAction(request.StatusId))
            {
                throw;
            }

            return WrongStatus(await statusName(request));
        }
    }

    /// <summary>
    /// What a harvest lot is recorded for (decision of 11/11/2026): an Accepted request whose harvest is not marked done, and not Fulfilled, which a request taken in full
    /// before that decision can be. Null when the lot may be recorded for it.
    /// </summary>
    public static async Task<AppError?> RefusesHarvestLotAsync(
        PurchaseRequest? request, IStatusCatalog statuses, IPurchaseRequestFulfilment fulfilment, CancellationToken cancellationToken) => request switch
    {
        null => AppError.Invalid(ObjectName),
        { StatusId: not StatusIds.PurchaseRequest.Accepted } => WrongStatus(statuses.DisplayNameOf(request.StatusId)),
        { HarvestCompletedAt: not null } => WrongStatus(HarvestDoneStatus),
        _ => (await fulfilment.FulfilledAmongAsync([request.Id], cancellationToken)).Contains(request.Id) ? WrongStatus(FulfilledStatus) : null,
    };

    /// <summary>
    /// The Owner may make an order from a request that waits for the answer or was accepted (a request accepted before orders existed has no order yet); the caller also refuses a Fulfilled one.
    /// An Ordered request has its order already, and a Declined or Cancelled one is finished.
    /// </summary>
    public static bool AllowsOrder(int statusId) => statusId is StatusIds.PurchaseRequest.AwaitingResponse or StatusIds.PurchaseRequest.Accepted;

    /// <summary>
    /// SALE-02 step 1, before the Fulfilled check. A request whose staff are being asked is not answered yet. An Ordered request is not cancelled: the Owner confirmed its order, which cancelling the request would cancel with it.
    /// </summary>
    public static bool AllowsCancel(int statusId) =>
        statusId is StatusIds.PurchaseRequest.AwaitingResponse or StatusIds.PurchaseRequest.AwaitingStaff or StatusIds.PurchaseRequest.Accepted
            or StatusIds.PurchaseRequest.AwaitingTraderAgreement;

    /// <summary>
    /// SALE-03 step 1: a response cannot be changed once it is sent (BR-SALE-02). Awaiting staff is still before the response: the Owner
    /// accepts once the staff agreed (decision of 31/10/2026), or declines.
    /// </summary>
    public static bool AllowsResponse(int statusId) => statusId is StatusIds.PurchaseRequest.AwaitingResponse or StatusIds.PurchaseRequest.AwaitingStaff;

    /// <summary>SALE-03.1: the Owner may also decline a request whose proposal the trader has not answered yet.</summary>
    public static bool AllowsDecline(int statusId) => AllowsResponse(statusId) || statusId == StatusIds.PurchaseRequest.AwaitingTraderAgreement;

    /// <summary>
    /// The Owner proposes other terms (owner decisions of 29/11/2026) while the request waits for the answer, also once its harvest is planned: the plan does not have
    /// enough people for the cages, or anything else changes. The trader agrees, sends other terms back, or refuses.
    /// </summary>
    public static bool AllowsProposal(int statusId) => statusId == StatusIds.PurchaseRequest.AwaitingResponse;

    /// <summary>The trader answers a proposal once (agrees, sends other terms back, or refuses), while the request waits for that answer.</summary>
    public static bool AllowsProposalAnswer(int statusId) => statusId == StatusIds.PurchaseRequest.AwaitingTraderAgreement;

    /// <summary>The harvest of a request is planned while the Owner may still answer it, also while the trader has not answered a proposal yet.</summary>
    public static bool AllowsHarvestPlan(int statusId) => AllowsResponse(statusId) || statusId == StatusIds.PurchaseRequest.AwaitingTraderAgreement;
}
