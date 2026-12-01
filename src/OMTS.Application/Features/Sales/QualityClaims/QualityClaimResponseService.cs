using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.QualityClaims;

/// <summary>
/// CLAIM-02 – only the Cooperative Owner responds (API filter), once, while the claim is Awaiting response (BR-CLAIM-02): a rejection, or an acceptance that leaves the trader to choose a return or ask
/// for a price cut, with a suggestion of the Owner if one is given (BF-05.1, decision of 01/12/2026; <see cref="QualityClaimAnswerService"/>). A price cut the trader asks for comes back here: the Owner
/// approves it or answers with another offer or none, and the trader's turn starts again (<see cref="QualityClaimExchange"/>). Nothing here changes the invoice or the customer debt: a return is
/// CLAIM-03 and a price cut SALE-07, which the Owner runs once both sides agree. The response is saved first; the trader is told afterwards, and a message that is not accepted undoes nothing (GFR-06).
/// </summary>
public sealed class QualityClaimResponseService(
    IQualityClaimRepository claims,
    IInvoiceSalesReturnCheck salesReturns,
    QualityClaimNotifications notifications,
    QualityClaimViews views,
    TraderMessageService traderMessages,
    ICurrentUser currentUser,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private const int MaxNoteLength = 1000;

    /// <summary>CLAIM-02.0: 409 MSG-CLAIM-03 when the invoice was cancelled or has a sales return; it can still be rejected.</summary>
    public async Task<Result<QualityClaimView>> AcceptAsync(Guid claimId, AcceptQualityClaim entry, CancellationToken cancellationToken)
    {
        var (claim, refused) = await LoadForAsync(claimId, entry.RowVersion, QualityClaimRules.AllowsResponse, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        if (InvalidOfferAndNote(entry, note, claim!.Invoice.Total) is { Count: > 0 } invalid)
        {
            return AppError.InvalidFields(invalid);
        }

        if (await CannotBeAcceptedAsync(claim.Invoice, cancellationToken) is { } refusal)
        {
            return refusal;
        }

        // No offer leaves the choice to the trader; one is a suggestion the trader may accept as it stands (BF-05.1).
        claim.Offer = entry.Offer;
        claim.OfferAmount = entry.Offer == QualityClaimOffer.PriceCutWholeInvoice ? entry.PriceCutAmount : null;
        return await SaveResponseAsync(claim, StatusIds.QualityClaim.OfferMade, note, "QualityClaim.OfferMade", cancellationToken);
    }

    /// <summary>CLAIM-02.1: only the note is checked; a cancelled or returned invoice does not stop a rejection.</summary>
    public async Task<Result<QualityClaimView>> RejectAsync(Guid claimId, RejectQualityClaim entry, CancellationToken cancellationToken)
    {
        var (claim, refused) = await LoadForAsync(claimId, entry.RowVersion, QualityClaimRules.AllowsResponse, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        if (note is null || note.Length > MaxNoteLength)
        {
            return AppError.Invalid("Note");
        }

        return await SaveResponseAsync(claim!, StatusIds.QualityClaim.Rejected, note, "QualityClaim.Rejected", cancellationToken);
    }

    /// <summary>
    /// BF-05.1: the Owner agrees to the price cut the trader asked for: Price cut requested → Accepted, the amount the trader asked for standing as the offer; SALE-07 then records it. 409 MSG-GEN-09 when
    /// the claim does not wait for the Owner's answer to a price cut, MSG-CLAIM-03 when the invoice was cancelled or returned in the meantime.
    /// </summary>
    public async Task<Result<QualityClaimView>> ApprovePriceCutAsync(Guid claimId, ApproveQualityClaimPriceCut entry, CancellationToken cancellationToken)
    {
        var (claim, refused) = await LoadForAsync(claimId, entry.RowVersion, QualityClaimRules.AllowsPriceCutAnswer, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        if (note?.Length > MaxNoteLength)
        {
            return AppError.Invalid("Note");
        }

        if (await CannotBeAcceptedAsync(claim!.Invoice, cancellationToken) is { } refusal)
        {
            return refusal;
        }

        return await SaveMoveAsync(claim, QualityClaimStep.ApprovedPriceCut, note, "QualityClaim.PriceCutApproved", cancellationToken);
    }

    /// <summary>
    /// BF-05.1: the Owner does not agree to the price cut the trader asked for and answers with another offer (another amount, or a return suggested) or none: Price cut requested → Offer made, the
    /// trader chooses again. Same fields and checks as accepting.
    /// </summary>
    public async Task<Result<QualityClaimView>> CounterAsync(Guid claimId, AcceptQualityClaim entry, CancellationToken cancellationToken)
    {
        var (claim, refused) = await LoadForAsync(claimId, entry.RowVersion, QualityClaimRules.AllowsPriceCutAnswer, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        if (InvalidOfferAndNote(entry, note, claim!.Invoice.Total) is { Count: > 0 } invalid)
        {
            return AppError.InvalidFields(invalid);
        }

        claim.Offer = entry.Offer;
        claim.OfferAmount = entry.Offer == QualityClaimOffer.PriceCutWholeInvoice ? entry.PriceCutAmount : null;
        return await SaveMoveAsync(claim, QualityClaimStep.Countered, note, "QualityClaim.OfferCountered", cancellationToken);
    }

    private static List<string> InvalidOfferAndNote(AcceptQualityClaim entry, string? note, decimal invoiceTotal)
    {
        var invalid = QualityClaimExchange.InvalidOffer(entry.Offer, entry.PriceCutAmount, invoiceTotal);
        if (note?.Length > MaxNoteLength)
        {
            invalid.Add("Note");
        }

        return invalid;
    }

    /// <summary>MSG-CLAIM-03 (CLAIM-02.0.E2) when the invoice was cancelled or has a sales return: nothing can be agreed on it any more; it can still be rejected.</summary>
    private async Task<AppError?> CannotBeAcceptedAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        var cause = invoice.StatusId == StatusIds.SalesInvoice.Cancelled ? "was cancelled"
            : await salesReturns.HasSalesReturnAsync(invoice.Id, cancellationToken) ? "has a sales return"
            : null;
        return cause is null ? null : AppError.Conflict(UserMessages.QualityClaimCannotBeAccepted(invoice.Code, cause));
    }

    // The status comes first: a claim already answered shows its status, not a stale form.
    private async Task<(QualityClaim? Claim, AppError? Refused)> LoadForAsync(Guid claimId, string? rowVersion, Func<int, bool> allows, CancellationToken cancellationToken)
    {
        var claim = await claims.GetForEditAsync(claimId, cancellationToken);
        if (claim is null)
        {
            return (null, AppError.NotFound);
        }

        if (!allows(claim.StatusId))
        {
            return (null, QualityClaimRules.WrongStatus(statusCatalog.DisplayNameOf(claim.StatusId)));
        }

        return (claim, await rowVersions.CheckAsync(claim, rowVersion, cancellationToken));
    }

    private async Task<Result<QualityClaimView>> SaveResponseAsync(QualityClaim claim, int newStatusId, string? note, string auditAction, CancellationToken cancellationToken)
    {
        var before = claim.StatusId;
        var now = timeProvider.GetUtcNow();
        claim.StatusId = newStatusId;
        claim.ResponseNote = note;
        claim.RespondedAt = now;
        claim.RespondedByAccountId = currentUser.AccountId;
        if (newStatusId == StatusIds.QualityClaim.OfferMade)
        {
            claims.AddRound(QualityClaimExchange.NextRound(claim, QualityClaimStep.Accepted, note, currentUser.AccountId!.Value, now));
        }
        audit.Record(new AuditEntry(auditAction, QualityClaimRules.RecordType)
        {
            RecordId = claim.Id,
            RecordCode = claim.Code,
            ZoneId = claim.Invoice.ZoneId,
            Before = new { Status = statusCatalog.CodeOf(before) },
            After = new { Status = statusCatalog.CodeOf(newStatusId), claim.Offer, claim.OfferAmount, Note = note, claim.InvoiceId },
        });
        var sending = await notifications.ResponseAsync(claim, cancellationToken);
        if (await QualityClaimRules.SaveAsync(unitOfWork, claim, c => statusCatalog.DisplayNameOf(c.StatusId), cancellationToken) is { } lost)
        {
            return lost;
        }

        if (sending.DeliveryStatusId == StatusIds.MessageDelivery.Sending)
        {
            await traderMessages.DeliverAsync(sending);
        }

        return await SavedViewAsync(claim.Id, cancellationToken);
    }

    /// <summary>A move of the Owner on a price cut (approve or answer): the status, the row of the move, the audit and MSG-CLAIM-08 to the trader, in one save.</summary>
    private async Task<Result<QualityClaimView>> SaveMoveAsync(QualityClaim claim, QualityClaimStep step, string? note, string auditAction, CancellationToken cancellationToken)
    {
        var before = claim.StatusId;
        var now = timeProvider.GetUtcNow();
        claim.StatusId = QualityClaimExchange.To(step);
        claims.AddRound(QualityClaimExchange.NextRound(claim, step, note, currentUser.AccountId!.Value, now));
        audit.Record(new AuditEntry(auditAction, QualityClaimRules.RecordType)
        {
            RecordId = claim.Id,
            RecordCode = claim.Code,
            ZoneId = claim.Invoice.ZoneId,
            Before = new { Status = statusCatalog.CodeOf(before) },
            After = new { Status = statusCatalog.CodeOf(claim.StatusId), claim.Offer, claim.OfferAmount, Note = note, claim.InvoiceId },
        });
        await notifications.CooperativeAnsweredAsync(claim, step, note, cancellationToken);
        if (await QualityClaimRules.SaveAsync(unitOfWork, claim, c => statusCatalog.DisplayNameOf(c.StatusId), QualityClaimRules.AllowsPriceCutAnswer, cancellationToken) is { } lost)
        {
            return lost;
        }

        return await SavedViewAsync(claim.Id, cancellationToken);
    }

    private async Task<QualityClaimView> SavedViewAsync(Guid claimId, CancellationToken cancellationToken)
    {
        var detail = await claims.GetDetailAsync(claimId, cancellationToken);
        var view = await views.ForStaffAsync(detail!, cancellationToken);
        var saved = UserMessages.Saved(QualityClaimRules.ObjectName);
        return view with { Message = saved.Text, MessageCode = saved.Code };
    }
}
