using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.QualityClaims;

/// <summary>
/// The exchange that follows the acceptance of a quality claim (BF-05.1, decision of 01/12/2026), in one place: from which status each move is made and the status it leads to.
/// <code>
/// Awaiting response ──Accepted (Owner)──────────────▶ Offer made          (the trader's turn; the acceptance carries no offer)
/// Offer made        ──ChoseReturn (trader)──────────▶ Accepted            (the oysters come back: CLAIM-03 carries it out)
/// Offer made        ──AcceptedOffer (trader)────────▶ Accepted            (the Owner's answer to a price cut as it stands)
/// Offer made        ──ProposedPriceCut (trader)─────▶ Price cut requested (the Owner's turn)
/// Offer made        ──Declined (trader)─────────────▶ Accepted            (not agreeing means the goods come back: a return)
/// Price cut requested ──ApprovedPriceCut (Owner)────▶ Accepted            (SALE-07 carries the agreed amount out)
/// Price cut requested ──Countered (Owner)───────────▶ Offer made          (another amount, a return suggested, or none: the trader chooses again)
/// </code>
/// Decisions of 01/12/2026: the Owner only accepts (no offer), a price cut is at most half the invoice total, and a trader who does not agree sends the goods back.
/// Accepted becomes Resolved when the return or the price adjustment is recorded (<see cref="QualityClaimResolutions"/>). Pure, so it is unit tested and the services cannot disagree.
/// </summary>
public static class QualityClaimExchange
{
    private static readonly Dictionary<QualityClaimStep, (int From, int To)> Moves = new()
    {
        [QualityClaimStep.Accepted] = (StatusIds.QualityClaim.AwaitingResponse, StatusIds.QualityClaim.OfferMade),
        [QualityClaimStep.ChoseReturn] = (StatusIds.QualityClaim.OfferMade, StatusIds.QualityClaim.Accepted),
        [QualityClaimStep.AcceptedOffer] = (StatusIds.QualityClaim.OfferMade, StatusIds.QualityClaim.Accepted),
        [QualityClaimStep.ProposedPriceCut] = (StatusIds.QualityClaim.OfferMade, StatusIds.QualityClaim.PriceCutRequested),
        [QualityClaimStep.Declined] = (StatusIds.QualityClaim.OfferMade, StatusIds.QualityClaim.Accepted),
        [QualityClaimStep.ApprovedPriceCut] = (StatusIds.QualityClaim.PriceCutRequested, StatusIds.QualityClaim.Accepted),
        [QualityClaimStep.Countered] = (StatusIds.QualityClaim.PriceCutRequested, StatusIds.QualityClaim.OfferMade),
    };

    /// <summary>The status a claim must stand in for <paramref name="step"/>.</summary>
    public static int From(QualityClaimStep step) => Moves[step].From;

    /// <summary>The status <paramref name="step"/> leads to.</summary>
    public static int To(QualityClaimStep step) => Moves[step].To;

    /// <summary>Whether <paramref name="step"/> can be made on a claim standing in <paramref name="statusId"/>.</summary>
    public static bool Allows(QualityClaimStep step, int statusId) => From(step) == statusId;

    /// <summary>The moves the trader makes; the others are the Owner's.</summary>
    public static bool ByTrader(QualityClaimStep step) =>
        step is QualityClaimStep.ChoseReturn or QualityClaimStep.AcceptedOffer or QualityClaimStep.ProposedPriceCut or QualityClaimStep.Declined;

    /// <summary>Whose turn it is: the Owner's on a new claim or a price cut asked for, the trader's while an offer waits; nobody's once agreed or ended.</summary>
    public static bool WaitsForTrader(int statusId) => statusId == StatusIds.QualityClaim.OfferMade;

    /// <summary>The largest share of the invoice total a price cut may take (decision of 01/12/2026).</summary>
    public const decimal MaxPriceCutShare = 0.5m;

    /// <summary>The largest price cut of an invoice: half its total, whole VND.</summary>
    public static decimal MaxPriceCut(decimal invoiceTotal) => decimal.Floor(invoiceTotal * MaxPriceCutShare);

    /// <summary>A price cut amount: above 0, whole VND (PM answer 12/11), at most half the invoice total (decision of 01/12/2026).</summary>
    public static bool ValidPriceCut(decimal? amount, decimal invoiceTotal) => amount is > 0m && amount <= MaxPriceCut(invoiceTotal) && decimal.Round(amount.Value) == amount;

    /// <summary>
    /// The invalid fields (MSG-GEN-01) of an offer the Owner puts forward when answering a price cut: an offer is optional (none leaves the choice to the trader) but must be known; a price cut needs a
    /// valid amount (<see cref="ValidPriceCut"/>) and a return none.
    /// </summary>
    public static List<string> InvalidOffer(QualityClaimOffer? offer, decimal? amount, decimal invoiceTotal)
    {
        var invalid = new List<string>();
        if (offer is { } given && !Enum.IsDefined(given))
        {
            invalid.Add("Offer");
        }

        if (offer == QualityClaimOffer.PriceCutWholeInvoice ? !ValidPriceCut(amount, invoiceTotal) : amount is not null)
        {
            invalid.Add("Price cut amount");
        }

        return invalid;
    }

    /// <summary>
    /// The row of the move, after the last one of the claim (loaded with its rounds), carrying the offer the claim stands on once the move is made. The caller adds it through the repository: a new
    /// row with its client key put in the collection of a tracked claim would be read as an update.
    /// </summary>
    public static QualityClaimRound NextRound(QualityClaim claim, QualityClaimStep step, string? note, Guid accountId, DateTimeOffset at) => new()
    {
        ClaimId = claim.Id,
        SortOrder = claim.Rounds.Count == 0 ? 1 : claim.Rounds.Max(r => r.SortOrder) + 1,
        Step = step,
        Offer = claim.Offer,
        Amount = claim.Offer == QualityClaimOffer.PriceCutWholeInvoice ? claim.OfferAmount : null,
        Note = note,
        At = at,
        AccountId = accountId,
    };
}
