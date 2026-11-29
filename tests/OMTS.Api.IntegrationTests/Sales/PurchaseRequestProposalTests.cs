using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Purchasing;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Constants;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;
using static OMTS.Api.IntegrationTests.Sales.PurchaseRequestTestKit;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>
/// Owner decision of 29/11/2026: a request carries the price per kg the trader offers; before planning the harvest the Owner may
/// propose fewer cages or another price, and the trader agrees (the terms and the Draft order follow) or refuses (the request is cancelled).
/// </summary>
public class PurchaseRequestProposalTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const decimal ListPricePerKg = 60_000m;

    [Fact]
    public async Task A_request_carries_the_traders_price_per_kg_or_else_the_sale_price_of_a_kg_and_the_estimated_kg_of_its_cages()
    {
        var (owner, trader, productId) = await WorldAsync();

        var offered = await PlaceAsync(trader.Client, productId, 10, 50_000m);
        var view = await owner.ViewedByStaffAsync(offered.Id());
        Assert.Equal(50_000m, view.GetProperty("pricePerKg").GetDecimal());
        Assert.Equal(50_000m, view.GetProperty("agreedPricePerKg").GetDecimal());
        Assert.Equal(10, view.GetProperty("agreedCages").GetInt32());
        // The line of the Draft order is in kg: 10 cages of the 25 kg of the Lồng unit, at the trader's price per kg (owner decisions of 29/11/2026).
        Assert.Equal((250m, 50_000m), await DraftLineAsync(owner, view));
        var estimate = view.GetProperty("estimate");
        Assert.Equal((25m, 250m, 12_500_000m), (estimate.GetProperty("kgPerCage").GetDecimal(), estimate.GetProperty("kg").GetDecimal(), estimate.GetProperty("amount").GetDecimal()));
        Assert.Equal(250m, (await trader.Client.MineAsync(offered.Id())).GetProperty("estimate").GetProperty("kg").GetDecimal());
        // The products the trader picks from carry the kg of a cage, not a price, so the form shows what the cages come to.
        var picked = (await trader.Client.GetFromJsonAsync<JsonElement>("/api/sales-products")).EnumerateArray().Single(p => p.Id() == productId);
        Assert.Equal(25m, picked.GetProperty("kgPerCage").GetDecimal());

        var listed = await PlaceAsync(trader.Client, productId, 4, null);
        Assert.Equal(ListPricePerKg, (await owner.ViewedByStaffAsync(listed.Id())).GetProperty("pricePerKg").GetDecimal());

        foreach (var wrong in new[] { 0m, -1_000m, 50_000.5m })
        {
            var refused = await trader.Client.PostAsJsonAsync("/api/me/purchase-requests",
                new { productId, requestedCages = 5, pickupDate = Today.AddDays(2), pricePerKg = wrong, clientOperationId = Guid.NewGuid() });
            Assert.Equal(["Price per kg"], await refused.InvalidFieldsAsync());
        }
    }

    [Fact]
    public async Task The_owner_proposes_the_trader_agrees_and_the_terms_and_the_draft_order_follow()
    {
        var (owner, trader, productId) = await WorldAsync();
        var request = await PlaceAsync(trader.Client, productId, 10, 50_000m);

        var proposed = await (await ProposeAsync(owner, request, 8, 52_000m, "Còn 8 lồng loại 1")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(StatusIds.PurchaseRequest.AwaitingTraderAgreement, proposed.GetProperty("statusId").GetInt32());
        var proposal = proposed.GetProperty("proposal");
        Assert.Equal((8, 52_000m, "Còn 8 lồng loại 1"), (proposal.GetProperty("cages").GetInt32(), proposal.GetProperty("pricePerKg").GetDecimal(), proposal.Text("note")));
        Assert.Equal(JsonValueKind.Null, proposal.GetProperty("agreedAt").ValueKind);
        // The trader's terms hold until the trader agrees, and nothing is accepted meanwhile.
        Assert.Equal(10, proposed.GetProperty("agreedCages").GetInt32());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/accept",
            new { acceptedCages = 8, pickupDate = Today.AddDays(2), payLaterAgreed = false, rowVersion = proposed.RowVersion() })).StatusCode);
        var mine = await trader.Client.MineAsync(request.Id());
        Assert.True(mine.GetProperty("canAnswerProposal").GetBoolean());
        Assert.Single((await factory.NotificationRowsAsync(request.Id())).InList().OfType(NotificationTypes.PurchaseRequestProposal));

        var agreed = await (await AnswerAsync(trader.Client, mine, "agree")).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(StatusIds.PurchaseRequest.AwaitingResponse, agreed.GetProperty("statusId").GetInt32());
        Assert.False(agreed.GetProperty("canAnswerProposal").GetBoolean());
        Assert.Equal((8, 52_000m), (agreed.GetProperty("agreedCages").GetInt32(), agreed.GetProperty("agreedPricePerKg").GetDecimal()));
        var staffView = await owner.ViewedByStaffAsync(request.Id());
        Assert.Equal((200m, 52_000m), await DraftLineAsync(owner, staffView));
        // Every active Owner is told (the shared test database holds several).
        Assert.All((await factory.NotificationRowsAsync(request.Id())).InList().OfType(NotificationTypes.PurchaseRequestProposalAnswered),
            n => Assert.Equal("MSG-SALE-28", n.MessageCode));
        Assert.NotEmpty((await factory.NotificationRowsAsync(request.Id())).InList().OfType(NotificationTypes.PurchaseRequestProposalAnswered));
        Assert.Equal(HttpStatusCode.Conflict, (await AnswerAsync(trader.Client, agreed, "agree")).StatusCode);

        // The Owner accepts at most the agreed cages.
        Assert.Equal(["Accepted cages"], await (await owner.AcceptAsync(staffView, 9)).InvalidFieldsAsync());
        (await owner.AcceptAsync(await owner.ViewedByStaffAsync(request.Id()), 8)).EnsureSuccessStatusCode();
    }

    // Owner decisions of 29/11/2026: the trader answers the proposal with other terms, which replace the terms; the Owner answers them again, and may propose again.
    [Fact]
    public async Task The_trader_sends_other_terms_back_and_the_owner_answers_them_again()
    {
        var (owner, trader, productId) = await WorldAsync();
        var request = await PlaceAsync(trader.Client, productId, 10, 50_000m);
        var proposed = await (await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/propose",
            new { cages = 8, pricePerKg = 48_000m, pickupDate = Today.AddDays(3), note = "Còn 8 lồng", rowVersion = request.RowVersion() })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(Today.AddDays(3), DateOnly.Parse(proposed.GetProperty("proposal").Text("pickupDate")!));
        Assert.Equal(HttpStatusCode.Conflict, (await CounterAsync(trader.Client, await PlaceAsync(trader.Client, productId, 5, 50_000m), 4, 48_000m, Today.AddDays(3))).StatusCode);
        var stranger = await factory.TraderAsync();
        var mine = await trader.Client.MineAsync(request.Id());
        Assert.Equal(HttpStatusCode.NotFound, (await CounterAsync(stranger.Client, mine, 9, 49_000m, Today.AddDays(3))).StatusCode);

        var countered = await (await CounterAsync(trader.Client, mine, 9, 49_000m, Today.AddDays(3), "Lấy 9 lồng")).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(StatusIds.PurchaseRequest.AwaitingResponse, countered.GetProperty("statusId").GetInt32());
        Assert.Equal((9, 49_000m, Today.AddDays(3)), (countered.GetProperty("requestedCages").GetInt32(), countered.GetProperty("pricePerKg").GetDecimal(), DateOnly.Parse(countered.Text("pickupDate")!)));
        Assert.Equal((9, 49_000m), (countered.GetProperty("agreedCages").GetInt32(), countered.GetProperty("agreedPricePerKg").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, countered.GetProperty("proposal").ValueKind);
        Assert.Equal("Lấy 9 lồng", countered.GetProperty("counter").Text("note"));
        Assert.False(countered.GetProperty("canAnswerProposal").GetBoolean());
        var staffView = await owner.ViewedByStaffAsync(request.Id());
        Assert.Equal((225m, 49_000m), await DraftLineAsync(owner, staffView));
        var order = await owner.GetFromJsonAsync<JsonElement>($"/api/sales-orders/{staffView.GetProperty("salesOrderId").GetGuid()}");
        Assert.Equal(Today.AddDays(3), DateOnly.FromDateTime(DateTimeOffset.Parse(order.Text("pickupAt")!).ToOffset(TimeSpan.FromHours(7)).DateTime));
        var told = (await factory.NotificationRowsAsync(request.Id())).InList().OfType(NotificationTypes.PurchaseRequestCountered).ToList();
        Assert.NotEmpty(told);
        Assert.All(told, n => Assert.Equal("MSG-SALE-30", n.MessageCode));

        // The Owner proposes again from the trader's terms, and an agreement makes the proposal the terms.
        (await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/propose", new { cages = 9, pricePerKg = 48_500m, rowVersion = staffView.RowVersion() })).EnsureSuccessStatusCode();
        var agreed = await (await AnswerAsync(trader.Client, await trader.Client.MineAsync(request.Id()), "agree")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((9, 48_500m, Today.AddDays(3)), (agreed.GetProperty("requestedCages").GetInt32(), agreed.GetProperty("pricePerKg").GetDecimal(), DateOnly.Parse(agreed.Text("agreedPickupDate")!)));
        Assert.NotEqual(JsonValueKind.Null, agreed.GetProperty("proposal").GetProperty("agreedAt").ValueKind);
    }

    [Fact]
    public async Task A_refused_proposal_cancels_the_request_and_its_draft_order()
    {
        var (owner, trader, productId) = await WorldAsync();
        var request = await PlaceAsync(trader.Client, productId, 10, 50_000m);
        var orderId = (await owner.ViewedByStaffAsync(request.Id())).GetProperty("salesOrderId").GetGuid();
        (await ProposeAsync(owner, request, 10, 58_000m, null)).EnsureSuccessStatusCode();

        var refused = await (await AnswerAsync(trader.Client, await trader.Client.MineAsync(request.Id()), "refuse", "Giá cao quá")).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(StatusIds.PurchaseRequest.Cancelled, refused.GetProperty("statusId").GetInt32());
        Assert.Equal("Giá cao quá", refused.Text("cancelReason"));
        var order = await owner.GetFromJsonAsync<JsonElement>($"/api/sales-orders/{orderId}");
        Assert.Equal(StatusIds.SalesOrder.Cancelled, order.GetProperty("statusId").GetInt32());
        var answers = (await factory.NotificationRowsAsync(request.Id())).InList().OfType(NotificationTypes.PurchaseRequestProposalAnswered).ToList();
        Assert.NotEmpty(answers);
        Assert.All(answers, n => Assert.Equal("MSG-SALE-29", n.MessageCode));
    }

    [Fact]
    public async Task A_proposal_changes_something_keeps_to_the_cages_asked_and_only_its_trader_answers_it()
    {
        var (owner, trader, productId) = await WorldAsync();
        var request = await PlaceAsync(trader.Client, productId, 10, 50_000m);

        Assert.Equal(HttpStatusCode.BadRequest, (await ProposeAsync(owner, request, 10, 50_000m, null)).StatusCode);
        Assert.Equal(["Proposed cages"], await (await ProposeAsync(owner, request, 11, 50_000m, null)).InvalidFieldsAsync());
        Assert.Equal(["Proposed price per kg"], await (await ProposeAsync(owner, request, 9, 0m, null)).InvalidFieldsAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await ProposeAsync(trader.Client, request, 9, 50_000m, null)).StatusCode);

        (await ProposeAsync(owner, request, 9, 50_000m, null)).EnsureSuccessStatusCode();
        var other = await factory.TraderAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await AnswerAsync(other.Client, await trader.Client.MineAsync(request.Id()), "agree")).StatusCode);

        // The Owner may still decline while the trader has not answered.
        (await owner.DeclineAsync(await owner.ViewedByStaffAsync(request.Id()))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await AnswerAsync(trader.Client, await trader.Client.MineAsync(request.Id()), "agree")).StatusCode);
    }

    private async Task<(HttpClient Owner, TraderActor Trader, Guid ProductId)> WorldAsync()
    {
        var owner = await factory.PurchasingOwnerAsync();
        var product = await (await owner.PostAsJsonAsync("/api/products", new
        {
            name = $"Hàu {NewCode()}",
            unitPrice = ListPricePerKg,
            units = new object[] { new { unitName = "Lồng", factor = 25, salePrice = 1_500_000m } },
        })).ReadAsync(HttpStatusCode.Created);
        return (owner, await factory.TraderAsync(), product.GetProperty("product").Id());
    }

    private static async Task<JsonElement> PlaceAsync(HttpClient trader, Guid productId, int cages, decimal? pricePerKg) =>
        (await (await trader.PostAsJsonAsync("/api/me/purchase-requests",
            new { productId, requestedCages = cages, pickupDate = Today.AddDays(2), pricePerKg, clientOperationId = Guid.NewGuid() })).ReadAsync(HttpStatusCode.Created))
        .GetProperty("request");

    private static Task<HttpResponseMessage> ProposeAsync(HttpClient client, JsonElement request, int cages, decimal pricePerKg, string? note) =>
        client.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/propose", new { cages, pricePerKg, note, rowVersion = request.RowVersion() });

    private static Task<HttpResponseMessage> CounterAsync(HttpClient trader, JsonElement request, int cages, decimal pricePerKg, DateOnly pickupDate, string? note = null) =>
        trader.PostAsJsonAsync($"/api/me/purchase-requests/{request.Id()}/counter", new { cages, pricePerKg, pickupDate, note, rowVersion = request.RowVersion() });

    private static Task<HttpResponseMessage> AnswerAsync(HttpClient trader, JsonElement request, string answer, string? reason = null) =>
        trader.PostAsJsonAsync($"/api/me/purchase-requests/{request.Id()}/{answer}", new { reason, rowVersion = request.RowVersion() });

    private static async Task<(decimal Quantity, decimal UnitPrice)> DraftLineAsync(HttpClient owner, JsonElement staffView)
    {
        var order = await owner.GetFromJsonAsync<JsonElement>($"/api/sales-orders/{staffView.GetProperty("salesOrderId").GetGuid()}");
        var line = Assert.Single(order.GetProperty("lines").EnumerateArray());
        return (line.GetProperty("quantity").GetDecimal(), line.GetProperty("unitPrice").GetDecimal());
    }
}
