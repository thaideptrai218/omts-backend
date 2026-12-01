using OMTS.Domain.Common;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Sales;

/// <summary>
/// One move of the exchange on an accepted quality claim (BF-05.1): who did what, with the offer and the amount it carried and the note. The rows are only added, never changed, so both sides
/// read the whole back and forth of a price cut; the claim itself holds the offer that stands now.
/// </summary>
public class QualityClaimRound : Entity
{
    public Guid ClaimId { get; set; }
    public QualityClaim Claim { get; set; } = null!;

    /// <summary>1, 2, … in the order of the moves.</summary>
    public int SortOrder { get; set; }

    public QualityClaimStep Step { get; set; }

    /// <summary>The offer the move puts forward or agrees to; null when the Owner leaves the choice to the trader, or the trader declines.</summary>
    public QualityClaimOffer? Offer { get; set; }

    /// <summary>The amount of a price cut, whole VND above 0; null for a return or no offer.</summary>
    public decimal? Amount { get; set; }

    public string? Note { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>The Owner or the trader account that made the move.</summary>
    public Guid AccountId { get; set; }
}
