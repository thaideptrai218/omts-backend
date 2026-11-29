using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Platform;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// The three notification types of purchase requests (BR-SALE-03), added to the caller's save. The actor of a new or cancelled
/// request is always a trader and the response goes to the trader, so the Owner is never told of the Owner's own action here:
/// <see cref="OwnerActorRecipientFilter"/> has nothing to remove and is not used (BR-SALE-03 keeps the Owner in anyway).
/// </summary>
public sealed class PurchaseRequestNotifications(
    INotificationDispatcher notifications,
    ICooperativeOwnerQuery owners,
    ICooperativeRepository cooperatives,
    TraderMessageService traderMessages)
{
    // "kept short for SMS" (MSG-SALE-03): the whole note stays in the notification list and on the request.
    private const int MaxNoteInSms = 80;

    /// <summary>MSG-SALE-01, a mandatory type: always pushed (BR-ACCOUNT-11).</summary>
    /// <param name="exceptAccountId">The Owner who recorded the request for a customer outside the app (OMTS-223), who is not told of it.</param>
    public async Task NewRequestAsync(PurchaseRequest request, CancellationToken cancellationToken, Guid? exceptAccountId = null) => await notifications.NotifyAsync(
        (await owners.GetActiveOwnerIdsAsync(cancellationToken)).Where(id => id != exceptAccountId).ToList(),
        new NotificationContent(
            NotificationTypes.PurchaseRequestNew,
            "New purchase request",
            UserMessages.PurchaseRequestNew(request.Customer.Name, request.RequestedCages, request.Product.Name, request.PickupDate, request.Note),
            Record(request)),
        cancellationToken);

    /// <summary>MSG-SALE-02.</summary>
    public async Task CancelledAsync(PurchaseRequest request, CancellationToken cancellationToken) => await notifications.NotifyAsync(
        await owners.GetActiveOwnerIdsAsync(cancellationToken),
        new NotificationContent(
            NotificationTypes.PurchaseRequestCancelled,
            "Purchase request cancelled",
            UserMessages.PurchaseRequestCancelled(
                request.Customer.Name, BusinessClock.ToBusinessDate(request.SentAt), request.RequestedCages, request.Product.Name, request.CancelReason),
            Record(request)),
        cancellationToken);

    /// <summary>
    /// MSG-SALE-03 to the trader account, and the sending row when the profile has a phone number (BR-SALE-03, BR-SALE-09): the
    /// caller delivers it after the save. A request's profile always has an account: requests are made only from a linked
    /// profile, and a merge moves them only to a kept profile, never away from a linked one. The row needs that account, so a
    /// profile without one would get nothing; SALE-06 makes the recipient optional when it sends to profiles with no account.
    /// </summary>
    public async Task<Notification?> ResponseAsync(PurchaseRequest request, CancellationToken cancellationToken)
    {
        if (request.Customer.AccountId is not { } accountId)
        {
            return null;
        }

        var cooperative = await cooperatives.GetCurrentAsync(cancellationToken)
            ?? throw new InvalidOperationException("The cooperative has not been created yet (run the bootstrap command).");
        // {cooperative_short_name}: empty until the Owner first saves the profile (FARM-01), when the full name stands in.
        var cooperativeName = cooperative.ShortName ?? cooperative.FullName;
        await notifications.NotifyAsync([accountId], Content(request, cooperativeName, request.ResponseNote), cancellationToken);
        return request.Customer.PhoneNumber is { } phone
            ? traderMessages.Queue(accountId, phone, Content(request, cooperativeName, ForSms(request.ResponseNote)))
            : null;
    }

    /// <summary>
    /// MSG-ORDER-04 to the trader account and, when the profile has a phone number, the sending row: the request became the order (DH). Sent through the channel of the response to a request
    /// (<see cref="NotificationTypes.PurchaseRequestResponse"/>); the caller delivers the row after its save, as for a response.
    /// </summary>
    public async Task<Notification?> OrderedAsync(PurchaseRequest request, SalesOrder order, CancellationToken cancellationToken)
    {
        if (request.Customer.AccountId is not { } accountId)
        {
            return null;
        }

        var cooperative = await cooperatives.GetCurrentAsync(cancellationToken)
            ?? throw new InvalidOperationException("The cooperative has not been created yet (run the bootstrap command).");
        var content = new NotificationContent(
            NotificationTypes.PurchaseRequestResponse,
            "Your purchase request was ordered",
            UserMessages.OrderPlacedNotice(cooperative.ShortName ?? cooperative.FullName, order.Code, order.PickupAt),
            Record(request));
        await notifications.NotifyAsync([accountId], content, cancellationToken);
        return request.Customer.PhoneNumber is { } phone ? traderMessages.Queue(accountId, phone, content) : null;
    }

    /// <summary>
    /// MSG-SALE-27 to the trader account and, when the profile has a phone number, the sending row (owner decision of 29/11/2026): the Owner
    /// proposes other terms. The caller delivers the row after its save, as for a response.
    /// </summary>
    public async Task<Notification?> ProposalAsync(PurchaseRequest request, CancellationToken cancellationToken)
    {
        if (request.Customer.AccountId is not { } accountId)
        {
            return null;
        }

        var cooperative = await cooperatives.GetCurrentAsync(cancellationToken)
            ?? throw new InvalidOperationException("The cooperative has not been created yet (run the bootstrap command).");
        NotificationContent Proposal(string? note) => new(
            NotificationTypes.PurchaseRequestProposal,
            "Proposed terms for your purchase request",
            UserMessages.PurchaseRequestProposed(
                cooperative.ShortName ?? cooperative.FullName, request.RequestedCages, request.Product.Name, request.ProposedCages!.Value, request.ProposedPricePerKg!.Value, note),
            Record(request));
        await notifications.NotifyAsync([accountId], Proposal(request.ProposalNote), cancellationToken);
        return request.Customer.PhoneNumber is { } phone ? traderMessages.Queue(accountId, phone, Proposal(ForSms(request.ProposalNote))) : null;
    }

    /// <summary>MSG-SALE-28 or MSG-SALE-29 to the Owners (owner decision of 29/11/2026): the trader agreed to the proposed terms, or refused them.</summary>
    public async Task ProposalAnsweredAsync(PurchaseRequest request, bool agreed, CancellationToken cancellationToken) => await notifications.NotifyAsync(
        await owners.GetActiveOwnerIdsAsync(cancellationToken),
        new NotificationContent(
            NotificationTypes.PurchaseRequestProposalAnswered,
            agreed ? "Proposed terms agreed" : "Proposed terms refused",
            UserMessages.PurchaseRequestProposalAnswered(
                request.Customer.Name, request.Code, request.ProposedCages!.Value, request.ProposedPricePerKg!.Value, agreed, agreed ? null : request.CancelReason),
            Record(request)),
        cancellationToken);

    /// <summary>MSG-SALE-30 to the Owners (owner decisions of 29/11/2026): the trader answered the proposed terms with other terms, now those of the request.</summary>
    public async Task CounteredAsync(PurchaseRequest request, CancellationToken cancellationToken) => await notifications.NotifyAsync(
        await owners.GetActiveOwnerIdsAsync(cancellationToken),
        new NotificationContent(
            NotificationTypes.PurchaseRequestCountered,
            "Other terms from the trader",
            UserMessages.PurchaseRequestCountered(request.Customer.Name, request.Code, request.RequestedCages, request.PricePerKg!.Value, request.PickupDate, request.CounterNote),
            Record(request)),
        cancellationToken);

    private static NotificationContent Content(PurchaseRequest request, string cooperativeName, string? note) => new(
        NotificationTypes.PurchaseRequestResponse,
        "Response to your purchase request",
        request.AcceptedCages is { } acceptedCages
            ? UserMessages.PurchaseRequestAccepted(
                cooperativeName, request.RequestedCages, request.Product.Name, acceptedCages, request.AgreedPickupDate!.Value, request.PayLaterAgreed == true, note)
            : UserMessages.PurchaseRequestDeclined(cooperativeName, request.RequestedCages, request.Product.Name, note!),
        Record(request));

    private static RelatedRecord Record(PurchaseRequest request) => new(RelatedRecordTypes.PurchaseRequest, request.Id);

    private static string? ForSms(string? note) => TraderMessageText.Shorten(note, MaxNoteInSms);
}
