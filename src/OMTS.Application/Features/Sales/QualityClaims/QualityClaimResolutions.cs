using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.QualityClaims;

/// <summary>Why a claim cannot be carried out by a return or a price adjustment of an invoice.</summary>
public enum QualityClaimResolutionRefusal
{
    None,

    /// <summary>The claim is on another invoice.</summary>
    OtherInvoice,

    /// <summary>The claim is not Accepted: the trader has not accepted an offer, or it was already carried out.</summary>
    NotAccepted,

    /// <summary>The accepted offer is not the one this action carries out (a return for a price cut, or the other way round).</summary>
    OtherOffer,
}

/// <summary>
/// The status moves of a quality claim once its accepted offer is carried out: Accepted → Resolved when a return or a price adjustment that stands is linked to it, and back to Accepted when that
/// one is cancelled. A claim is carried out once, so a Resolved claim accepts no second return or adjustment until the first is cancelled.
/// </summary>
public sealed class QualityClaimResolutions(IQualityClaimRepository claims, IStatusCatalog statusCatalog, AuditLogService audit, IUnitOfWork unitOfWork)
{
    public const string ResolvedAction = "QualityClaim.Resolved";
    public const string ReopenedAction = "QualityClaim.Reopened";

    /// <summary>The refusal, or None when a return (<see cref="QualityClaimOffer.ReturnAllGoods"/>) or a price adjustment (<see cref="QualityClaimOffer.PriceCutWholeInvoice"/>) of this invoice can carry the claim out.</summary>
    public static QualityClaimResolutionRefusal Refusal(QualityClaim claim, Guid? invoiceId, QualityClaimOffer offer)
    {
        if (invoiceId is not null && claim.InvoiceId != invoiceId)
        {
            return QualityClaimResolutionRefusal.OtherInvoice;
        }

        if (claim.StatusId != StatusIds.QualityClaim.Accepted)
        {
            return QualityClaimResolutionRefusal.NotAccepted;
        }

        return claim.Offer == offer ? QualityClaimResolutionRefusal.None : QualityClaimResolutionRefusal.OtherOffer;
    }

    /// <summary>
    /// The claim, tracked, when it can be carried out by <paramref name="offer"/> on this invoice (any invoice when <paramref name="invoiceId"/> is null: the claim names it): 400 for another invoice,
    /// an unknown claim or another offer, 409 MSG-GEN-09 when it is not Accepted.
    /// </summary>
    public async Task<Result<QualityClaim>> LoadAsync(Guid claimId, Guid? invoiceId, QualityClaimOffer offer, CancellationToken cancellationToken)
    {
        if (await claims.GetForEditAsync(claimId, cancellationToken) is not { } claim)
        {
            return AppError.Invalid("Quality claim");
        }

        return Refusal(claim, invoiceId, offer) switch
        {
            QualityClaimResolutionRefusal.None => claim,
            QualityClaimResolutionRefusal.NotAccepted => QualityClaimRules.WrongStatus(statusCatalog.DisplayNameOf(claim.StatusId)),
            _ => AppError.Invalid("Quality claim"),
        };
    }

    /// <summary>Accepted → Resolved, linked to the return or price adjustment named; part of the save of the caller.</summary>
    public void Resolve(QualityClaim claim, string sourceKind, string sourceCode)
    {
        Move(claim, StatusIds.QualityClaim.Resolved, ResolvedAction, new { SourceKind = sourceKind, SourceCode = sourceCode });
    }

    /// <summary>Resolved → Accepted after the return or price adjustment that carried the claim out was cancelled; a claim in another status is left as it is.</summary>
    public async Task ReopenAsync(Guid claimId, string sourceKind, string sourceCode, string reason, CancellationToken cancellationToken)
    {
        if (await claims.GetForEditAsync(claimId, cancellationToken) is { } claim && claim.StatusId == StatusIds.QualityClaim.Resolved)
        {
            Move(claim, StatusIds.QualityClaim.Accepted, ReopenedAction, new { SourceKind = sourceKind, SourceCode = sourceCode }, reason);
        }
    }

    private void Move(QualityClaim claim, int newStatusId, string action, object detail, string? reason = null)
    {
        var before = claim.StatusId;
        claim.StatusId = newStatusId;
        unitOfWork.MarkChanged(claim);
        audit.Record(new AuditEntry(action, QualityClaimRules.RecordType)
        {
            RecordId = claim.Id,
            RecordCode = claim.Code,
            ZoneId = claim.Invoice?.ZoneId,
            Reason = reason,
            Before = new { Status = statusCatalog.CodeOf(before) },
            After = new { Status = statusCatalog.CodeOf(newStatusId), claim.Offer, claim.OfferAmount, claim.InvoiceId, Source = detail },
        });
    }
}
