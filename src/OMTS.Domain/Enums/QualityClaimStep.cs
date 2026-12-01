namespace OMTS.Domain.Enums;

/// <summary>
/// One move of the exchange that follows the acceptance of a quality claim (BF-05.1, decision of 01/12/2026): the Cooperative Owner accepts and leaves the choice to the trader, the trader chooses a return
/// or asks for a price cut, and a price cut goes back and forth until one side agrees to the amount of the other.
/// </summary>
public enum QualityClaimStep
{
    /// <summary>The Owner accepted the claim: the trader now chooses a return or a price cut, with the Owner's suggestion if one was given.</summary>
    Accepted,

    /// <summary>The trader chose to send all the goods back.</summary>
    ChoseReturn,

    /// <summary>The trader asked for a price cut of the whole invoice for an amount.</summary>
    ProposedPriceCut,

    /// <summary>The Owner agreed to the amount the trader asked for.</summary>
    ApprovedPriceCut,

    /// <summary>The Owner did not agree to the amount and answered with another one, or with none to let the trader choose again.</summary>
    Countered,

    /// <summary>The trader agreed to the Owner's suggestion as it stands.</summary>
    AcceptedOffer,

    /// <summary>The trader agreed to nothing: the claim ends without a return or a price cut.</summary>
    Declined,
}
