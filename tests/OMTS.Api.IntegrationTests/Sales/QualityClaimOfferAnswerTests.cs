using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Harvest;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Sales.SalesCatalogueTestKit;
using static OMTS.Api.IntegrationTests.Sales.SalesInvoiceTestKit;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>
/// CLAIM-02 as BF-05.1 (decisions of 01/12/2026): the Owner only accepts, the trader chooses a return or asks for a price cut of at most half the invoice, accepts the Owner's answer to it, or
/// does not agree, which sends the goods back. The trader answers only their own claim and only on their turn; an open exchange keeps the invoice claimed.
/// </summary>
public class QualityClaimOfferAnswerTests
{
    private static Task<decimal> TotalAsync(AuthApiFactory api, Guid invoiceId) =>
        api.QueryAsync(db => db.SalesInvoices.AsNoTracking().Where(i => i.Id == invoiceId).Select(i => i.Total).SingleAsync());

    [Fact]
    public async Task A_price_cut_asked_by_the_trader_is_above_zero_whole_and_at_most_half_the_invoice()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        var half = decimal.Floor(await TotalAsync(api, c.World.InvoiceId) / 2);
        await (await c.Owner.AcceptClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);

        foreach (var amount in new decimal?[] { null, 0m, -1m, half + 1m, 1.5m })
        {
            Assert.Equal(["Price cut amount"], await (await c.World.Trader.Client.ProposePriceCutAsync(c.Id, amount)).InvalidFieldsAsync());
        }

        var asked = (await (await c.World.Trader.Client.ProposePriceCutAsync(c.Id, half)).ReadAsync(HttpStatusCode.OK)).GetProperty("claim");
        Assert.Equal((StatusIds.QualityClaim.PriceCutRequested, half), (asked.GetProperty("statusId").GetInt32(), asked.Money("offerAmount")));
    }

    [Fact]
    public async Task The_owners_answer_to_a_price_cut_is_at_most_half_the_invoice_and_the_trader_sees_it()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        var half = decimal.Floor(await TotalAsync(api, c.World.InvoiceId) / 2);
        await (await c.Owner.AcceptClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);
        await (await c.World.Trader.Client.ProposePriceCutAsync(c.Id, half)).ReadAsync(HttpStatusCode.OK);
        var rowVersion = (await c.Owner.ClaimAsStaffAsync(c.Id)).Text("rowVersion");

        Assert.Equal(["Price cut amount"], await (await c.Owner.CounterOfferAsync(c.Id, rowVersion, "PriceCutWholeInvoice", half + 1m)).InvalidFieldsAsync());
        Assert.Equal(["Price cut amount"], await (await c.Owner.CounterOfferAsync(c.Id, rowVersion, "ReturnAllGoods", 10_000m)).InvalidFieldsAsync());
        await (await c.Owner.CounterOfferAsync(c.Id, rowVersion, "PriceCutWholeInvoice", 45_000m)).ReadAsync(HttpStatusCode.OK);

        var seen = await (await c.World.Trader.Client.GetAsync($"/api/me/quality-claims/{c.Id}")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((StatusIds.QualityClaim.OfferMade, 45_000m), (seen.GetProperty("statusId").GetInt32(), seen.Money("offerAmount")));
    }

    [Fact]
    public async Task The_trader_accepts_the_owners_answer_once_and_it_changes_neither_invoice_nor_debt()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        var profile = c.World.Trader.Profile;
        await (await c.Owner.AcceptClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);
        await (await c.World.Trader.Client.ProposePriceCutAsync(c.Id, 50_000m)).ReadAsync(HttpStatusCode.OK);
        await (await c.Owner.CounterOfferAsync(c.Id, (await c.Owner.ClaimAsStaffAsync(c.Id)).Text("rowVersion"), "PriceCutWholeInvoice", 20_000m)).ReadAsync(HttpStatusCode.OK);
        var debtBefore = await c.Owner.CustomerDebtAsync(profile.Id);
        var totalBefore = await api.QueryAsync(db => db.SalesInvoices.AsNoTracking().Where(i => i.Id == c.World.InvoiceId).Select(i => new { i.Total, i.StatusId, i.PriceCutTotal }).SingleAsync());

        var answer = await (await c.World.Trader.Client.AcceptOfferAsync(c.Id, "Ok, thanks")).ReadAsync(HttpStatusCode.OK);

        var claim = answer.GetProperty("claim");
        Assert.Equal(StatusIds.QualityClaim.Accepted, claim.GetProperty("statusId").GetInt32());
        Assert.Equal(("Ok, thanks", 20_000m), (claim.GetProperty("answer").Text("note"), claim.Money("offerAmount")));
        Assert.Equal("MSG-GEN-05", answer.Text("messageCode"));
        Assert.Equal(1, await api.QueryAsync(db => db.AuditEvents.CountAsync(e => e.RecordId == c.Id && e.Action == "QualityClaim.OfferAccepted" && e.ZoneId == c.World.Sale.ZoneId)));
        Assert.Equal(debtBefore, await c.Owner.CustomerDebtAsync(profile.Id));
        Assert.Equal(totalBefore, await api.QueryAsync(db => db.SalesInvoices.AsNoTracking().Where(i => i.Id == c.World.InvoiceId).Select(i => new { i.Total, i.StatusId, i.PriceCutTotal }).SingleAsync()));

        // Once: a second answer, either way, sees the status that won.
        await (await c.World.Trader.Client.DeclineOfferAsync(c.Id)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
        await (await c.World.Trader.Client.AcceptOfferAsync(c.Id)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
    }

    [Fact]
    public async Task Nothing_to_accept_right_after_the_acceptance_the_trader_chooses()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        await (await c.Owner.AcceptClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(["Offer"], await (await c.World.Trader.Client.AcceptOfferAsync(c.Id)).InvalidFieldsAsync());
        Assert.Equal(StatusIds.QualityClaim.OfferMade, (await api.QueryAsync(db => db.QualityClaims.AsNoTracking().SingleAsync(x => x.Id == c.Id))).StatusId);
    }

    [Fact]
    public async Task Not_agreeing_sends_the_goods_back_with_or_without_a_note()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        await (await c.Owner.AcceptClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);
        await (await c.World.Trader.Client.ProposePriceCutAsync(c.Id, 50_000m)).ReadAsync(HttpStatusCode.OK);
        await (await c.Owner.CounterOfferAsync(c.Id, (await c.Owner.ClaimAsStaffAsync(c.Id)).Text("rowVersion"), "PriceCutWholeInvoice", 10_000m)).ReadAsync(HttpStatusCode.OK);

        var answer = await (await c.World.Trader.Client.DeclineOfferAsync(c.Id)).ReadAsync(HttpStatusCode.OK);

        var claim = answer.GetProperty("claim");
        Assert.Equal(StatusIds.QualityClaim.Accepted, claim.GetProperty("statusId").GetInt32());
        Assert.Equal(QualityClaimOffer.ReturnAllGoods, claim.ReadOffer());
        Assert.Equal(JsonValueKind.Null, claim.GetProperty("offerAmount").ValueKind);
        Assert.Equal(JsonValueKind.Null, claim.GetProperty("answer").GetProperty("note").ValueKind);
        Assert.Equal(1, await api.QueryAsync(db => db.AuditEvents.CountAsync(e => e.RecordId == c.Id && e.Action == "QualityClaim.OfferDeclined")));
    }

    [Fact]
    public async Task Only_the_trader_of_the_claim_answers_and_only_on_their_turn()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        var other = await api.TraderAsync();

        // Awaiting response: nothing to answer yet.
        await (await c.World.Trader.Client.ChooseReturnAsync(c.Id)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
        await (await c.World.Trader.Client.DeclineOfferAsync(c.Id)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
        await (await c.Owner.RejectClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);
        await (await c.World.Trader.Client.ChooseReturnAsync(c.Id)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");

        var offered = await api.QaClaimedAsync();
        await (await offered.Owner.AcceptClaimAsync(offered.Id, offered.RowVersion)).ReadAsync(HttpStatusCode.OK);
        await (await other.Client.ChooseReturnAsync(offered.Id)).ProblemAsync(HttpStatusCode.NotFound, "NOT_FOUND");
        await (await other.Client.ProposePriceCutAsync(offered.Id, 10_000m)).ProblemAsync(HttpStatusCode.NotFound, "NOT_FOUND");
        await (await other.Client.DeclineOfferAsync(offered.Id)).ProblemAsync(HttpStatusCode.NotFound, "NOT_FOUND");
        await (await offered.Owner.ChooseReturnAsync(offered.Id)).ProblemAsync(HttpStatusCode.Forbidden, "MSG-GEN-08");
        Assert.Equal(StatusIds.QualityClaim.OfferMade, (await api.QueryAsync(db => db.QualityClaims.AsNoTracking().SingleAsync(x => x.Id == offered.Id))).StatusId);
    }

    [Fact]
    public async Task A_note_of_the_trader_is_at_most_a_thousand_characters_and_an_open_exchange_keeps_the_invoice_claimed()
    {
        using var api = new QualityClaimApiFactory();
        var c = await api.QaClaimedAsync();
        await (await c.Owner.AcceptClaimAsync(c.Id, c.RowVersion)).ReadAsync(HttpStatusCode.OK);

        await (await c.World.Trader.Client.PostClaimAsync(c.World.InvoiceId)).ProblemAsync(HttpStatusCode.Conflict, "MSG-GEN-09");
        Assert.Equal(["Note"], await (await c.World.Trader.Client.ChooseReturnAsync(c.Id, new string('x', 1001))).InvalidFieldsAsync());
        await (await c.World.Trader.Client.ChooseReturnAsync(c.Id, new string('x', 1000))).ReadAsync(HttpStatusCode.OK);
    }
}
