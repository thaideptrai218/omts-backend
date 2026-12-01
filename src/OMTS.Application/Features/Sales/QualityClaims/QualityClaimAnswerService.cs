using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.QualityClaims;

/// <summary>
/// CLAIM-02, the trader's side (BF-05.1, decisions of 01/12/2026): once the Owner has accepted the claim, the trader whose profile it names chooses, while it is the trader's turn (Offer made), to send
/// all the goods back, to ask for a price cut of at most half the invoice (the Owner then approves it or answers, <see cref="QualityClaimResponseService"/>), to accept the Owner's answer as it stands, or
/// not to agree, which sends the goods back as well. A
/// claim of another trader is not found. No move changes the invoice or the customer debt: the return (CLAIM-03) or the price cut (SALE-07) that an agreement leads to is run by the Owner. Each move is a
/// row of the exchange, audited with the trader as the actor, and the Owners are told (MSG-CLAIM-07).
/// </summary>
public sealed class QualityClaimAnswerService(
    IQualityClaimRepository claims,
    QualityClaimViews views,
    QualityClaimNotifications notifications,
    IStatusCatalog statusCatalog,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private const int MaxNoteLength = 1000;

    /// <summary>Accepts the Owner's suggestion as it stands: 400 MSG-GEN-01 on <c>Offer</c> when the Owner left the choice to the trader (nothing to accept: choose a return or ask for a price cut).</summary>
    public Task<Result<QualityClaimSaved>> AcceptAsync(Guid accountId, Guid claimId, AnswerQualityClaimOffer entry, CancellationToken cancellationToken) =>
        AnswerAsync(accountId, claimId, entry.Note, QualityClaimStep.AcceptedOffer, claim => claim.Offer is null ? AppError.Invalid("Offer") : null, cancellationToken);

    /// <summary>Does not agree (decision of 01/12/2026): the goods come back, so the claim is Accepted with a return, as when the trader chooses one.</summary>
    public Task<Result<QualityClaimSaved>> DeclineAsync(Guid accountId, Guid claimId, AnswerQualityClaimOffer entry, CancellationToken cancellationToken) =>
        AnswerAsync(accountId, claimId, entry.Note, QualityClaimStep.Declined, SendsTheGoodsBack, cancellationToken);

    /// <summary>Chooses to send all the goods back, whatever the Owner suggested: the claim is Accepted with a return, which the Owner carries out when the oysters are back (CLAIM-03).</summary>
    public Task<Result<QualityClaimSaved>> ChooseReturnAsync(Guid accountId, Guid claimId, AnswerQualityClaimOffer entry, CancellationToken cancellationToken) =>
        AnswerAsync(accountId, claimId, entry.Note, QualityClaimStep.ChoseReturn, SendsTheGoodsBack, cancellationToken);

    /// <summary>
    /// Asks for a price cut of the whole invoice: <c>amount</c> above 0, at most half the invoice total, whole VND (400 MSG-GEN-01 on <c>Price cut amount</c> otherwise). The claim waits for the Owner
    /// (Price cut requested), who approves the amount or answers with another one.
    /// </summary>
    public Task<Result<QualityClaimSaved>> ProposePriceCutAsync(Guid accountId, Guid claimId, ProposeQualityClaimPriceCut entry, CancellationToken cancellationToken) =>
        AnswerAsync(accountId, claimId, entry.Note, QualityClaimStep.ProposedPriceCut, claim =>
        {
            if (!QualityClaimExchange.ValidPriceCut(entry.Amount, claim.Invoice.Total))
            {
                return AppError.Invalid("Price cut amount");
            }

            claim.Offer = QualityClaimOffer.PriceCutWholeInvoice;
            claim.OfferAmount = entry.Amount;
            return null;
        }, cancellationToken);

    private static AppError? SendsTheGoodsBack(QualityClaim claim)
    {
        claim.Offer = QualityClaimOffer.ReturnAllGoods;
        claim.OfferAmount = null;
        return null;
    }

    /// <param name="apply">Checks the move against the claim and sets the offer it stands on; an error refuses the move and nothing is saved.</param>
    private async Task<Result<QualityClaimSaved>> AnswerAsync(
        Guid accountId, Guid claimId, string? rawNote, QualityClaimStep step, Func<QualityClaim, AppError?> apply, CancellationToken cancellationToken)
    {
        var claim = await claims.GetForEditAsync(claimId, cancellationToken);
        if (claim is null || claim.Customer.AccountId != accountId)
        {
            return AppError.NotFound;
        }

        // The status first: a claim already answered shows its status, not a stale form.
        if (!QualityClaimExchange.Allows(step, claim.StatusId))
        {
            return QualityClaimRules.WrongStatus(statusCatalog.DisplayNameOf(claim.StatusId));
        }

        var note = PurchaseRequestRules.CleanText(rawNote);
        if (note?.Length > MaxNoteLength)
        {
            return AppError.Invalid("Note");
        }

        if (apply(claim) is { } refused)
        {
            return refused;
        }

        var before = claim.StatusId;
        var now = timeProvider.GetUtcNow();
        claim.StatusId = QualityClaimExchange.To(step);
        claim.AnsweredAt = now;
        claim.AnswerNote = note;
        claims.AddRound(QualityClaimExchange.NextRound(claim, step, note, accountId, now));
        audit.Record(new AuditEntry(AuditActionOf(step), QualityClaimRules.RecordType)
        {
            RecordId = claim.Id,
            RecordCode = claim.Code,
            ZoneId = claim.Invoice.ZoneId,
            Before = new { Status = statusCatalog.CodeOf(before) },
            After = new { Status = statusCatalog.CodeOf(claim.StatusId), claim.Offer, claim.OfferAmount, Note = note, claim.InvoiceId },
        });
        await notifications.TraderAnsweredAsync(claim, step, cancellationToken);
        if (await QualityClaimRules.SaveAsync(unitOfWork, claim, c => statusCatalog.DisplayNameOf(c.StatusId), QualityClaimRules.AllowsAnswer, cancellationToken) is { } lost)
        {
            return lost;
        }

        var detail = await claims.GetDetailAsync(claim.Id, cancellationToken);
        var saved = UserMessages.Saved(QualityClaimRules.ObjectName);
        return new QualityClaimSaved(await views.ForTraderAsync(detail!, cancellationToken), saved.Text, saved.Code);
    }

    // The names of the first two stay as they were, so the audit history reads the same before and after BF-05.1.
    private static string AuditActionOf(QualityClaimStep step) => step switch
    {
        QualityClaimStep.AcceptedOffer => "QualityClaim.OfferAccepted",
        QualityClaimStep.Declined => "QualityClaim.OfferDeclined",
        QualityClaimStep.ChoseReturn => "QualityClaim.ReturnChosen",
        _ => "QualityClaim.PriceCutRequested",
    };
}
