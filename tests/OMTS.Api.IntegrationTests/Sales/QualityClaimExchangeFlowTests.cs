using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Purchasing;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Sales.SalesInvoiceTestKit;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>BF-05.1 (decision of 01/12/2026): after the Owner accepts, the trader chooses a return or asks for a price cut, and a price cut goes back and forth until one side agrees.</summary>
public class QualityClaimExchangeFlowTests
{
    private static async Task<string?> RowVersionAsync(ClaimWorld world, Guid claimId) => (await world.Sale.Owner.Client.ClaimAsStaffAsync(claimId)).Text("rowVersion");

    private static Task<int> StatusAsync(AuthApiFactory api, Guid claimId) =>
        api.QueryAsync(db => db.QualityClaims.Where(c => c.Id == claimId).Select(c => c.StatusId).SingleAsync());

    [Fact]
    public async Task A_price_cut_goes_back_and_forth_until_the_owner_approves_the_amount_and_the_price_adjustment_carries_it_out()
    {
        using var api = new QualityClaimApiFactory();
        var world = await api.ClaimWorldAsync();
        var owner = world.Sale.Owner.Client;
        var trader = world.Trader.Client;
        var claimId = (await trader.SubmitClaimAsync(world.InvoiceId)).Id();

        // The Owner accepts and leaves the choice: the trader's turn, no offer yet, the first round recorded.
        var accepted = await (await owner.AcceptLeavingChoiceAsync(claimId, await RowVersionAsync(world, claimId), "Chọn trả hàng hoặc giảm giá")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(StatusIds.QualityClaim.OfferMade, accepted.GetProperty("statusId").GetInt32());
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("offer").ValueKind);
        Assert.Equal("Accepted", Assert.Single(accepted.GetProperty("rounds").EnumerateArray()).Text("step"));
        // Nothing to accept as it stands: the trader chooses or asks.
        Assert.Equal(["Offer"], await (await trader.AcceptOfferAsync(claimId)).InvalidFieldsAsync());

        // The trader asks for 100,000; the Owner is told and answers with 60,000.
        Assert.Equal(["Price cut amount"], await (await trader.ProposePriceCutAsync(claimId, 150_001m)).InvalidFieldsAsync()); // above half the invoice
        var asked = await (await trader.ProposePriceCutAsync(claimId, 100_000m, "Hàu chết nhiều")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(StatusIds.QualityClaim.PriceCutRequested, asked.GetProperty("claim").GetProperty("statusId").GetInt32());
        Assert.Single((await api.NotificationRowsAsync(claimId)).InList().OfType(NotificationTypes.QualityClaimTraderAnswer));
        await (await trader.ProposePriceCutAsync(claimId, 90_000m)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09"); // the Owner's turn

        var countered = await (await owner.CounterOfferAsync(claimId, await RowVersionAsync(world, claimId), "PriceCutWholeInvoice", 60_000m)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((StatusIds.QualityClaim.OfferMade, 60_000m), (countered.GetProperty("statusId").GetInt32(), countered.Money("offerAmount")));

        // The trader asks for 80,000; the Owner approves it: Accepted with 80,000, four rounds after the acceptance.
        await (await trader.ProposePriceCutAsync(claimId, 80_000m)).ReadAsync(HttpStatusCode.OK);
        var approved = await (await owner.ApprovePriceCutAsync(claimId, await RowVersionAsync(world, claimId))).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((StatusIds.QualityClaim.Accepted, 80_000m), (approved.GetProperty("statusId").GetInt32(), approved.Money("offerAmount")));
        Assert.Equal(
            ["Accepted", "ProposedPriceCut", "Countered", "ProposedPriceCut", "ApprovedPriceCut"],
            approved.GetProperty("rounds").EnumerateArray().Select(r => r.Text("step")).ToArray());
        Assert.Equal(2, (await api.NotificationRowsAsync(claimId)).InList().OfType(NotificationTypes.QualityClaimCooperativeAnswer).Count());

        // The agreed amount is what the price adjustment takes off, with nothing paid back now: the claim is Resolved.
        var saved = await (await owner.PostAsJsonAsync("/api/sales-price-adjustments", new { claimId, reason = "Theo khiếu nại", rowVersion = await RowVersionAsync(world, claimId) })).ReadAsync(HttpStatusCode.Created);
        Assert.Equal(80_000m, saved.GetProperty("adjustment").Money("amount"));
        Assert.Equal(StatusIds.QualityClaim.Resolved, await StatusAsync(api, claimId));
    }

    [Fact]
    public async Task The_owner_only_accepts_the_trader_may_choose_a_return_and_the_invoice_takes_no_new_claim_meanwhile()
    {
        using var api = new QualityClaimApiFactory();
        var world = await api.ClaimWorldAsync();
        var owner = world.Sale.Owner.Client;
        var trader = world.Trader.Client;
        var claimId = (await trader.SubmitClaimAsync(world.InvoiceId)).Id();
        // An older client still sends an offer: the acceptance does not keep it.
        var accepted = await (await owner.AcceptClaimAsync(claimId, await RowVersionAsync(world, claimId), offer: "PriceCutWholeInvoice", priceCutAmount: 50_000m)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("offer").ValueKind);

        // The exchange keeps the invoice under its claim.
        await (await trader.PostClaimAsync(world.InvoiceId)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");

        var chosen = await (await trader.ChooseReturnAsync(claimId, "Tôi trả lại hàng")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(StatusIds.QualityClaim.Accepted, chosen.GetProperty("claim").GetProperty("statusId").GetInt32());
        Assert.Equal(QualityClaimOffer.ReturnAllGoods, chosen.GetProperty("claim").ReadOffer());
        Assert.Equal(JsonValueKind.Null, chosen.GetProperty("claim").GetProperty("offerAmount").ValueKind);

        // Agreed: no move goes back.
        await (await owner.CounterOfferAsync(claimId, await RowVersionAsync(world, claimId), null)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
        await (await trader.DeclineOfferAsync(claimId)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
    }

    [Fact]
    public async Task The_owner_may_answer_a_price_cut_with_none_so_the_trader_chooses_again_and_not_agreeing_sends_the_goods_back()
    {
        using var api = new QualityClaimApiFactory();
        var world = await api.ClaimWorldAsync();
        var owner = world.Sale.Owner.Client;
        var trader = world.Trader.Client;
        var claimId = (await trader.SubmitClaimAsync(world.InvoiceId)).Id();
        await (await owner.AcceptLeavingChoiceAsync(claimId, await RowVersionAsync(world, claimId))).ReadAsync(HttpStatusCode.OK);
        await (await trader.ProposePriceCutAsync(claimId, 150_000m)).ReadAsync(HttpStatusCode.OK);

        var none = await (await owner.CounterOfferAsync(claimId, await RowVersionAsync(world, claimId), null, note: "Mức này cao quá")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((StatusIds.QualityClaim.OfferMade, JsonValueKind.Null), (none.GetProperty("statusId").GetInt32(), none.GetProperty("offer").ValueKind));

        var declined = (await (await trader.DeclineOfferAsync(claimId)).ReadAsync(HttpStatusCode.OK)).GetProperty("claim");
        Assert.Equal((StatusIds.QualityClaim.Accepted, QualityClaimOffer.ReturnAllGoods), (declined.GetProperty("statusId").GetInt32(), declined.ReadOffer()));
    }
}
