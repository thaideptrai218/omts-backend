using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>BF-05.1 (decisions of 01/12/2026): the exchange after a quality claim is accepted; a price cut is at most half the invoice, and not agreeing sends the goods back.</summary>
public class QualityClaimExchangeTests
{
    private const int Awaiting = StatusIds.QualityClaim.AwaitingResponse;
    private const int OfferMade = StatusIds.QualityClaim.OfferMade;
    private const int PriceCutRequested = StatusIds.QualityClaim.PriceCutRequested;
    private const int Accepted = StatusIds.QualityClaim.Accepted;

    [Theory]
    [InlineData(QualityClaimStep.Accepted, Awaiting, OfferMade)]
    [InlineData(QualityClaimStep.ChoseReturn, OfferMade, Accepted)]
    [InlineData(QualityClaimStep.AcceptedOffer, OfferMade, Accepted)]
    [InlineData(QualityClaimStep.ProposedPriceCut, OfferMade, PriceCutRequested)]
    [InlineData(QualityClaimStep.Declined, OfferMade, Accepted)] // not agreeing sends the goods back
    [InlineData(QualityClaimStep.ApprovedPriceCut, PriceCutRequested, Accepted)]
    [InlineData(QualityClaimStep.Countered, PriceCutRequested, OfferMade)]
    public void Each_move_goes_from_one_status_to_the_next(QualityClaimStep step, int from, int to)
    {
        Assert.True(QualityClaimExchange.Allows(step, from));
        Assert.Equal(to, QualityClaimExchange.To(step));
    }

    [Fact]
    public void Every_move_has_its_place_in_the_exchange()
    {
        Assert.All(Enum.GetValues<QualityClaimStep>(), step => QualityClaimExchange.To(step));
    }

    [Fact]
    public void The_trader_moves_only_on_its_turn_and_the_owner_only_on_a_price_cut_asked_for()
    {
        Assert.False(QualityClaimExchange.Allows(QualityClaimStep.ProposedPriceCut, PriceCutRequested)); // waiting for the Owner: the trader cannot ask again
        Assert.False(QualityClaimExchange.Allows(QualityClaimStep.ChoseReturn, Awaiting)); // not accepted yet
        Assert.False(QualityClaimExchange.Allows(QualityClaimStep.ApprovedPriceCut, OfferMade)); // the trader's turn
        Assert.False(QualityClaimExchange.Allows(QualityClaimStep.Countered, Accepted)); // agreed: nothing goes back
        Assert.False(QualityClaimExchange.Allows(QualityClaimStep.Accepted, OfferMade)); // the acceptance happens once
    }

    [Fact]
    public void The_moves_of_the_trader_are_told_apart_from_the_owners()
    {
        var byTrader = Enum.GetValues<QualityClaimStep>().Where(QualityClaimExchange.ByTrader).ToHashSet();
        Assert.Equal(
            new HashSet<QualityClaimStep> { QualityClaimStep.ChoseReturn, QualityClaimStep.ProposedPriceCut, QualityClaimStep.AcceptedOffer, QualityClaimStep.Declined },
            byTrader);
        Assert.True(QualityClaimExchange.WaitsForTrader(OfferMade));
        Assert.False(QualityClaimExchange.WaitsForTrader(PriceCutRequested));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(150_000, true)] // half the invoice
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(150_001, false)] // above half
    [InlineData(300_000, false)]
    public void A_price_cut_is_above_zero_and_at_most_half_the_invoice_total(int amount, bool valid)
    {
        Assert.Equal(valid, QualityClaimExchange.ValidPriceCut(amount, 300_000m));
    }

    [Fact]
    public void A_price_cut_is_whole_dong_and_needs_an_amount()
    {
        Assert.Equal(150_250m, QualityClaimExchange.MaxPriceCut(300_501m)); // half, rounded down to the dong
        Assert.False(QualityClaimExchange.ValidPriceCut(1_000.5m, 300_000m));
        Assert.False(QualityClaimExchange.ValidPriceCut(null, 300_000m));
    }

    [Fact]
    public void An_offer_is_optional_a_price_cut_needs_its_amount_and_a_return_none()
    {
        Assert.Empty(QualityClaimExchange.InvalidOffer(null, null, 300_000m)); // the trader chooses
        Assert.Empty(QualityClaimExchange.InvalidOffer(QualityClaimOffer.ReturnAllGoods, null, 300_000m));
        Assert.Empty(QualityClaimExchange.InvalidOffer(QualityClaimOffer.PriceCutWholeInvoice, 50_000m, 300_000m));
        Assert.Equal(["Price cut amount"], QualityClaimExchange.InvalidOffer(QualityClaimOffer.PriceCutWholeInvoice, null, 300_000m));
        Assert.Equal(["Price cut amount"], QualityClaimExchange.InvalidOffer(QualityClaimOffer.PriceCutWholeInvoice, 200_000m, 300_000m)); // above half
        Assert.Equal(["Price cut amount"], QualityClaimExchange.InvalidOffer(QualityClaimOffer.ReturnAllGoods, 50_000m, 300_000m));
        Assert.Equal(["Price cut amount"], QualityClaimExchange.InvalidOffer(null, 50_000m, 300_000m));
        Assert.Equal(["Offer"], QualityClaimExchange.InvalidOffer((QualityClaimOffer)7, null, 300_000m));
    }

    [Fact]
    public void A_round_follows_the_last_and_carries_the_offer_the_claim_stands_on()
    {
        var claim = new QualityClaim { Offer = QualityClaimOffer.PriceCutWholeInvoice, OfferAmount = 80_000m };
        var accountId = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(7));

        var first = QualityClaimExchange.NextRound(claim, QualityClaimStep.ProposedPriceCut, "80 nghìn thôi", accountId, at);
        claim.Rounds.Add(first);
        claim.Offer = QualityClaimOffer.ReturnAllGoods;
        claim.OfferAmount = null;
        var second = QualityClaimExchange.NextRound(claim, QualityClaimStep.Countered, null, accountId, at);

        Assert.Equal((1, QualityClaimOffer.PriceCutWholeInvoice, 80_000m, "80 nghìn thôi"), (first.SortOrder, first.Offer, first.Amount, first.Note));
        Assert.Equal((2, QualityClaimOffer.ReturnAllGoods, (decimal?)null), (second.SortOrder, second.Offer, second.Amount));
        Assert.Equal(claim.Id, second.ClaimId);
    }
}
