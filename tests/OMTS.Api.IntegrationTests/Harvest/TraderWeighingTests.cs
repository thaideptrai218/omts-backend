using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using static OMTS.Api.IntegrationTests.Harvest.HarvestPlanTestKit;
using static OMTS.Api.IntegrationTests.Sales.SalesInvoiceTestKit;
using static OMTS.Api.IntegrationTests.Sales.SalesOrderTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>
/// The trader weighs beside the cooperative and agrees to the weighing (owner decision of 24/11/2026): the trader of a lot is the one trader account of the orders its harvest plan serves; they weigh
/// their own cages, see them beside the cooperative's, agree to the cooperative's completed weighing, and the lot is invoiced only with that agreement.
/// </summary>
public class TraderWeighingTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static string Mine(Guid lotId, string? action = null) => action is null ? $"/api/me/weighings/{lotId}" : $"/api/me/weighings/{lotId}/{action}";

    private static async Task<JsonElement> SheetAsync(HttpClient client, string route) => await (await client.GetAsync(route)).ReadAsync(HttpStatusCode.OK);

    private static Task<HttpResponseMessage> AgreeAsync(HttpClient trader, Guid lotId, JsonElement sheet) =>
        trader.PostAsJsonAsync(Mine(lotId, "agree"), new { rowVersion = sheet.Text("rowVersion") });

    /// <summary>A sale setup, a trader with an order of theirs, and the line of an assigned plan of the raft (lane 3) that serves the order.</summary>
    private async Task<(Sales.SaleSetup Sale, Sales.TraderActor Buyer, Guid LineId)> TraderPlanAsync(params Guid[] moreOrders)
    {
        var sale = await factory.SaleSetupAsync();
        var buyer = await Sales.PurchaseRequestTestKit.TraderAsync(factory);
        var owner = sale.Owner.Client;
        var order = (await owner.CreateOrderAsync(OrderBody(buyer.Profile.Id, sale.ProductId, await owner.BaseUnitIdAsync(sale.ProductId)))).GetProperty("order");
        var plan = await owner.AssignedPlanAsync(PlanBody(PlanLine(sale.RaftId, [3])).WithPlanField("salesOrderIds", new[] { order.Id() }.Concat(moreOrders).ToArray()));
        return (sale, buyer, plan.LineId());
    }

    /// <summary>Sells the lot to the order its plan serves, the only one that may take it while it is open.</summary>
    private static async Task<HttpResponseMessage> SellLotAsync(Sales.SaleSetup sale, Guid customerId, Guid lotId)
    {
        var orderCode = (await SheetAsync(sale.Owner.Client, $"/api/harvest-lots/{lotId}/cages")).GetProperty("orderCodes")[0].GetString();
        var order = await SheetAsync(sale.Owner.Client, $"/api/sales-orders/by-code/{orderCode}");
        var invoice = Invoice(customerId, [Line(sale.ProductId, lotId, 1m)], Cash(ListPrice), lotId);
        invoice["salesOrderId"] = order.Id();
        return await sale.Manager.Client.PostInvoiceAsync(invoice);
    }

    [Fact]
    public async Task The_trader_weighs_beside_the_cooperative_and_the_lot_is_invoiced_only_once_they_agree()
    {
        var (sale, buyer, lineId) = await TraderPlanAsync();
        var lotId = (await sale.Owner.Client.HarvestLotAsync(sale.RaftId, HarvestFields.OfLanes(3).FromPlanLine(lineId))).Id();

        var staff = await SheetAsync(sale.Owner.Client, $"/api/harvest-lots/{lotId}/cages");
        Assert.Equal((buyer.Profile.Name, true, false), (staff.Text("traderName"), staff.GetProperty("needsAgreement").GetBoolean(), staff.GetProperty("canAgree").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, staff.GetProperty("agreement").ValueKind);
        Assert.Single(staff.GetProperty("orderCodes").EnumerateArray());

        // A cage sent again after a lost answer is weighed once.
        var operation = Guid.NewGuid();
        (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 12.5m, clientOperationId = operation })).EnsureSuccessStatusCode();
        var mine = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 12.5m, clientOperationId = operation })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((1, 12.5m, true), (mine.GetProperty("traderCages").GetArrayLength(), mine.Kg("traderCagesKg"), mine.GetProperty("canAgree").GetBoolean()));
        Assert.Equal(12.5m, (await SheetAsync(sale.Owner.Client, $"/api/harvest-lots/{lotId}/cages")).Kg("traderCagesKg"));

        var row = (await buyer.Client.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items").EnumerateArray().Single();
        Assert.Equal((lotId, true, false, 1), (row.GetProperty("lotId").GetGuid(), row.GetProperty("needsAgreement").GetBoolean(), row.GetProperty("agreed").GetBoolean(), row.GetProperty("traderCageCount").GetInt32()));

        var refused = await (await SellLotAsync(sale, buyer.Profile.Id, lotId)).ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(("MSG-GEN-09", "WEIGHING_NOT_AGREED", staff.Text("lotCode")), (refused.Text("code"), refused.Text("reasonCode"), refused.Text("lotCode")));

        // The trader agrees to the cooperative's kg, whatever their own cages say; a retry after a lost answer finds the agreement.
        var agreed = await (await AgreeAsync(buyer.Client, lotId, mine)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((staff.Kg("weighedKg"), false, false), (agreed.GetProperty("agreement").Kg("agreedKg"), agreed.GetProperty("needsAgreement").GetBoolean(), agreed.GetProperty("canAgree").GetBoolean()));
        (await AgreeAsync(buyer.Client, lotId, mine)).EnsureSuccessStatusCode();
        Assert.True((await buyer.Client.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items")[0].GetProperty("agreed").GetBoolean());

        await (await SellLotAsync(sale, buyer.Profile.Id, lotId)).ReadAsync(HttpStatusCode.Created);
    }

    [Fact]
    public async Task The_trader_agrees_only_to_a_completed_weighing_and_again_after_it_is_completed_at_another_kg()
    {
        var (sale, buyer, lineId) = await TraderPlanAsync();
        var owner = sale.Owner.Client;
        var lotId = (await owner.RecordLotAsync(sale.RaftId, HarvestFields.OfLanes(3).FromPlanLine(lineId))).Id();

        // Both weigh while the lot awaits its weighing; nothing to agree to yet.
        (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 40m })).EnsureSuccessStatusCode();
        var waiting = await (await owner.PostCageAsync(lotId.ToString(), null, 41m)).ReadAsync(HttpStatusCode.OK);
        Assert.False((await SheetAsync(buyer.Client, Mine(lotId))).GetProperty("canAgree").GetBoolean());
        Assert.Equal("MSG-GEN-09", await (await AgreeAsync(buyer.Client, lotId, waiting)).ErrorCodeAsync());

        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new { rowVersion = waiting.Text("rowVersion") })).EnsureSuccessStatusCode();
        var completed = await SheetAsync(buyer.Client, Mine(lotId));
        Assert.Equal((41m, 40m, true), (completed.Kg("weighedKg"), completed.Kg("traderCagesKg"), completed.GetProperty("canAgree").GetBoolean()));
        (await AgreeAsync(buyer.Client, lotId, completed)).EnsureSuccessStatusCode();

        // The cooperative corrects its cage: until it completes again the agreement holds for the weighing the lot still has, and there is nothing new to agree to.
        var cageId = completed.GetProperty("cages")[0].Id();
        var corrected = await (await owner.PutAsJsonAsync($"/api/harvest-lots/{lotId}/cages/{cageId}", new { kg = 40m })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((true, false), (corrected.GetProperty("needsCompleting").GetBoolean(), corrected.GetProperty("needsAgreement").GetBoolean()));

        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new { rowVersion = corrected.Text("rowVersion") })).EnsureSuccessStatusCode();
        var again = await SheetAsync(buyer.Client, Mine(lotId));
        Assert.Equal((JsonValueKind.Null, true, true), (again.GetProperty("agreement").ValueKind, again.GetProperty("needsAgreement").GetBoolean(), again.GetProperty("canAgree").GetBoolean()));
        Assert.Equal(40m, (await (await AgreeAsync(buyer.Client, lotId, again)).ReadAsync(HttpStatusCode.OK)).GetProperty("agreement").Kg("agreedKg"));
    }

    // The trader's cages are the same slots as the cooperative's, Lồng 1 … the cages counted at the harvest (owner decision of 30/11/2026), and over the count by number (02/12/2026).
    [Fact]
    public async Task The_trader_weighs_the_slots_of_the_lot_by_number_and_a_taken_slot_is_refused()
    {
        var (sale, buyer, lineId) = await TraderPlanAsync();
        var lotId = (await sale.Owner.Client.RecordLotAsync(sale.RaftId, new HarvestFields { Lanes = ["3"], Cages = "2" }.FromPlanLine(lineId))).Id();

        var second = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 12m, number = 2 })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal([2], second.GetProperty("traderCages").EnumerateArray().Select(c => c.GetProperty("number").GetInt32()));
        Assert.Equal(2, second.GetProperty("cageSlots").GetInt32());

        var taken = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 13m, number = 2 })).ReadAsync(HttpStatusCode.BadRequest);
        Assert.Equal(("MSG-GEN-01", "Number"), (taken.Text("code"), taken.Text("field")));

        var next = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 14m })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal([1, 2], next.GetProperty("traderCages").EnumerateArray().Select(c => c.GetProperty("number").GetInt32()));

        var full = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 15m })).ReadAsync(HttpStatusCode.BadRequest);
        Assert.Equal(("MSG-GEN-01", "Cages"), (full.Text("code"), full.Text("field")));
        var extra = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 15m, number = 3 })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal([1, 2, 3], extra.GetProperty("traderCages").EnumerateArray().Select(c => c.GetProperty("number").GetInt32()));
        var third = extra.GetProperty("traderCages").EnumerateArray().Single(c => c.GetProperty("number").GetInt32() == 3).Id();
        (await buyer.Client.DeleteAsync($"/api/me/weighings/{lotId}/cages/{third}")).EnsureSuccessStatusCode();

        var removed = await (await buyer.Client.DeleteAsync($"/api/me/weighings/{lotId}/cages/{next.GetProperty("traderCages")[0].Id()}")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal([2], removed.GetProperty("traderCages").EnumerateArray().Select(c => c.GetProperty("number").GetInt32()));
        var reused = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 16m })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal([1, 2], reused.GetProperty("traderCages").EnumerateArray().Select(c => c.GetProperty("number").GetInt32()));
    }

    [Fact]
    public async Task Only_the_trader_of_the_lot_reads_and_weighs_it_and_staff_do_not_use_these_routes()
    {
        var (sale, buyer, lineId) = await TraderPlanAsync();
        var lotId = (await sale.Owner.Client.HarvestLotAsync(sale.RaftId, HarvestFields.OfLanes(3).FromPlanLine(lineId))).Id();
        var other = await Sales.PurchaseRequestTestKit.TraderAsync(factory);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.GetAsync(Mine(lotId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 10m })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsJsonAsync(Mine(lotId, "agree"), new { rowVersion = "" })).StatusCode);
        Assert.Empty((await other.Client.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items").EnumerateArray());

        // A lot harvested for a walk-in order has no trader: no trader sees it, and it needs no agreement.
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Client.GetAsync(Mine(sale.LotId))).StatusCode);
        var walkIn = await SheetAsync(sale.Owner.Client, $"/api/harvest-lots/{sale.LotId}/cages");
        Assert.Equal((JsonValueKind.Null, false), (walkIn.GetProperty("traderName").ValueKind, walkIn.GetProperty("needsAgreement").GetBoolean()));

        Assert.Equal("MSG-GEN-01", await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "cages"), new { kg = 0m })).ErrorCodeAsync());
        Assert.Equal("MSG-GEN-08", await (await sale.Manager.Client.GetAsync("/api/me/weighings")).ErrorCodeAsync());
        Assert.Equal("MSG-GEN-08", await (await sale.Owner.Client.GetAsync(Mine(lotId))).ErrorCodeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/me/weighings")).StatusCode);
    }

    [Fact]
    public async Task A_lot_harvested_for_two_traders_has_a_sheet_for_each_and_each_trader_sees_and_agrees_only_their_own()
    {
        var other = await Sales.PurchaseRequestTestKit.TraderAsync(factory);
        var sale = await factory.SaleSetupAsync();
        var owner = sale.Owner.Client;
        var unit = await owner.BaseUnitIdAsync(sale.ProductId);
        var buyer = await Sales.PurchaseRequestTestKit.TraderAsync(factory);
        var orders = new[]
        {
            (await owner.CreateOrderAsync(OrderBody(buyer.Profile.Id, sale.ProductId, unit))).GetProperty("order").Id(),
            (await owner.CreateOrderAsync(OrderBody(other.Profile.Id, sale.ProductId, unit))).GetProperty("order").Id(),
        };
        var plan = await owner.AssignedPlanAsync(PlanBody(PlanLine(sale.RaftId, [3])).WithPlanField("salesOrderIds", orders));
        var lotId = (await owner.HarvestLotAsync(sale.RaftId, HarvestFields.OfLanes(3).FromPlanLine(plan.LineId()))).Id();

        // The lot has one sheet per order; the routes of before the sheets name no sheet, so they refuse.
        var summary = await SheetAsync(owner, $"/api/harvest-lots/{lotId}/sheets");
        var sheets = summary.GetProperty("sheets").EnumerateArray().ToList();
        Assert.Equal(2, sheets.Count);
        Assert.Equal("SEVERAL_WEIGHING_SHEETS", (await (await owner.GetAsync($"/api/harvest-lots/{lotId}/cages")).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));

        // Each trader lists and opens only their own sheet.
        var mine = (await buyer.Client.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items").EnumerateArray().Single();
        var theirs = (await other.Client.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items").EnumerateArray().Single();
        Assert.NotEqual(mine.GetProperty("sheetId").GetGuid(), theirs.GetProperty("sheetId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Client.GetAsync($"/api/me/weighings/{theirs.GetProperty("sheetId").GetGuid()}")).StatusCode);

        // Weighing and completing the first sheet leaves the second as it was; only the first trader agrees.
        var first = mine.GetProperty("sheetId").GetGuid();
        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/sheets/{first}/cages", new { kg = 41m })).EnsureSuccessStatusCode();
        var cages = await SheetAsync(owner, $"/api/harvest-lots/{lotId}/sheets/{first}/cages");
        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/sheets/{first}/weigh", new { rowVersion = cages.Text("rowVersion") })).EnsureSuccessStatusCode();
        var asTrader = await SheetAsync(buyer.Client, $"/api/me/weighings/{first}");
        (await buyer.Client.PostAsJsonAsync($"/api/me/weighings/{first}/agree", new { rowVersion = asTrader.Text("rowVersion") })).EnsureSuccessStatusCode();
        var second = await SheetAsync(other.Client, $"/api/me/weighings/{theirs.GetProperty("sheetId").GetGuid()}");
        Assert.Equal((JsonValueKind.Null, true), (second.GetProperty("weighedKg").ValueKind, second.GetProperty("needsAgreement").GetBoolean()));
    }

    // Owner decision of 02/12/2026: the harvest of a purchase request is planned and locked, the Owner accepts the request, and only then are its cages weighed.
    [Fact]
    public async Task The_lot_of_a_purchase_request_is_weighed_only_once_the_owner_accepted_the_request()
    {
        var sale = await factory.SaleSetupAsync();
        var owner = sale.Owner.Client;
        var buyer = await Sales.PurchaseRequestTestKit.TraderAsync(factory);
        var request = await Sales.PurchaseRequestTestKit.PlaceAsync(buyer.Client, sale.ProductId, 10);
        var orderId = (await Sales.PurchaseRequestTestKit.ViewedByStaffAsync(owner, request.Id())).GetProperty("salesOrderId").GetGuid();
        // Owner decision of 08/12/2026: the plan is not confirmed while the request waits; nothing is locked or changed.
        var draft = await owner.CreatePlanAsync(PlanBody(PlanLine(sale.RaftId, [3])).WithPlanField("salesOrderIds", new[] { orderId }));
        Assert.Equal(request.Text("code"), draft.GetProperty("orders")[0].Text("unacceptedRequestCode"));
        var unconfirmed = await (await owner.PostAsJsonAsync($"{PlanRoute}/{draft.Id()}/confirm", new { confirmShort = true })).ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(("MSG-GEN-09", "REQUEST_NOT_ACCEPTED", request.Text("code")), (unconfirmed.Text("code"), unconfirmed.Text("reasonCode"), unconfirmed.GetProperty("requestCodes")[0].GetString()));
        Assert.Equal(draft.StatusId(), (await owner.GetPlanAsync(draft.Id())).StatusId());

        await factory.UpdateAsync<PurchaseRequest>(request.Id(), r => r.StatusId = StatusIds.PurchaseRequest.Accepted);
        var plan = await owner.PlanCommandAsync(draft.Id(), "assign");
        var lotId = (await owner.HarvestLotAsync(sale.RaftId, HarvestFields.OfLanes(3).FromPlanLine(plan.LineId()))).Id();
        // A request that is not accepted can still reach a confirmed plan (an order added later), so the weighing keeps its own check.
        await factory.UpdateAsync<PurchaseRequest>(request.Id(), r => r.StatusId = StatusIds.PurchaseRequest.AwaitingResponse);

        // The sheet says why the cooperative cannot weigh yet; the trader still weighs their own cages.
        var sheet = await SheetAsync(owner, $"/api/harvest-lots/{lotId}/cages");
        Assert.Equal((request.Text("code"), false), (sheet.Text("awaitingRequestCode"), sheet.GetProperty("canEdit").GetBoolean()));
        Assert.True((await SheetAsync(buyer.Client, Mine(lotId))).GetProperty("canEdit").GetBoolean());

        var refused = await (await owner.PostCageAsync(lotId.ToString(), null, 12.5m)).ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(("MSG-GEN-09", "REQUEST_NOT_ACCEPTED", request.Text("code")), (refused.Text("code"), refused.Text("reasonCode"), refused.Text("requestCode")));
        var completing = await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new { rowVersion = sheet.Text("rowVersion") });
        Assert.Equal("REQUEST_NOT_ACCEPTED", (await completing.ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));

        await factory.UpdateAsync<PurchaseRequest>(request.Id(), r => r.StatusId = StatusIds.PurchaseRequest.Accepted);
        var weighed = await (await owner.PostCageAsync(lotId.ToString(), null, 12.5m)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((JsonValueKind.Null, true, 1), (weighed.GetProperty("awaitingRequestCode").ValueKind, weighed.GetProperty("canEdit").GetBoolean(), weighed.GetProperty("cages").GetArrayLength()));
    }

    // Owner decision of 02/12/2026: completing sends the weighing to the trader, who agrees or reports the wrong cages with their kg and a note; the cooperative weighs each again or keeps its kg
    // with a reason and sends it again, until the trader agrees. Each move tells the other side.
    [Fact]
    public async Task The_trader_reports_wrong_cages_and_the_cooperative_answers_each_until_the_trader_agrees()
    {
        var (sale, buyer, lineId) = await TraderPlanAsync();
        var owner = sale.Owner.Client;
        var lotId = (await owner.RecordLotAsync(sale.RaftId, new HarvestFields { Lanes = ["3"], Cages = "2" }.FromPlanLine(lineId))).Id();
        (await owner.PostCageAsync(lotId.ToString(), null, 41m)).EnsureSuccessStatusCode();
        var weighed = await (await owner.PostCageAsync(lotId.ToString(), null, 42m)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(("Weighing", false), (weighed.Text("stage"), (await SheetAsync(buyer.Client, Mine(lotId))).GetProperty("canDispute").GetBoolean()));
        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new { rowVersion = weighed.Text("rowVersion") })).EnsureSuccessStatusCode();

        var sent = await SheetAsync(buyer.Client, Mine(lotId));
        Assert.Equal(("AwaitingTrader", true, true), (sent.Text("stage"), sent.GetProperty("canDispute").GetBoolean(), sent.GetProperty("canAgree").GetBoolean()));

        var invalid = await buyer.Client.PostAsJsonAsync(Mine(lotId, "dispute"),
            new { rowVersion = sent.Text("rowVersion"), cages = new object[] { new { number = 3, kg = 40m }, new { number = 1, kg = 0m } } });
        Assert.Equal(["Cage 1 kg", "Cage 3"], (await Sales.PurchaseRequestTestKit.InvalidFieldsAsync(invalid)).Order());

        var disputed = await (await buyer.Client.PostAsJsonAsync(Mine(lotId, "dispute"), new
        {
            rowVersion = sent.Text("rowVersion"),
            cages = new object[] { new { number = 2, kg = 40m }, new { number = 1, kg = 39.5m, note = "Cân thiếu" } },
        })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(("AwaitingCooperative", 1, false), (disputed.Text("stage"), disputed.GetProperty("round").GetInt32(), disputed.GetProperty("canDispute").GetBoolean()));
        var reported = disputed.GetProperty("disputes");
        Assert.Equal((2, 1, 41m, 39.5m, "Cân thiếu"), (reported.GetArrayLength(), reported[0].GetProperty("cageNumber").GetInt32(), reported[0].Kg("cooperativeKg"), reported[0].Kg("traderKg"), reported[0].Text("traderNote")));
        Assert.Equal(JsonValueKind.Null, reported[0].GetProperty("answer").ValueKind);
        // One report at a time: the cooperative answers this one first.
        var twice = await buyer.Client.PostAsJsonAsync(Mine(lotId, "dispute"), new { rowVersion = disputed.Text("rowVersion"), cages = new[] { new { number = 1, kg = 39m } } });
        Assert.Equal("MSG-GEN-09", (await twice.ReadAsync(HttpStatusCode.Conflict)).Text("code"));

        // The cooperative weighs cage 1 again and keeps cage 2, which needs a reason.
        var staff = await SheetAsync(owner, $"/api/harvest-lots/{lotId}/cages");
        Assert.Equal("AwaitingCooperative", staff.Text("stage"));
        var first = staff.GetProperty("cages").EnumerateArray().Single(c => c.GetProperty("number").GetInt32() == 1).Id();
        var reweighed = await (await owner.PutAsJsonAsync($"/api/harvest-lots/{lotId}/cages/{first}", new { kg = 40m })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal("AwaitingCooperative", reweighed.Text("stage"));
        var noReason = await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new { rowVersion = reweighed.Text("rowVersion") });
        Assert.Equal(["Cage 2 answer"], await Sales.PurchaseRequestTestKit.InvalidFieldsAsync(noReason));
        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new
        {
            rowVersion = reweighed.Text("rowVersion"),
            answers = new[] { new { cageNumber = 2, note = "Cân lại trước mặt thương lái, đúng 42 kg" } },
        })).EnsureSuccessStatusCode();

        var answered = await SheetAsync(buyer.Client, Mine(lotId));
        Assert.Equal(("AwaitingTrader", 82m, true), (answered.Text("stage"), answered.Kg("weighedKg"), answered.GetProperty("canDispute").GetBoolean()));
        var answers = answered.GetProperty("disputes").EnumerateArray().Select(d => d.GetProperty("answer")).ToList();
        Assert.Equal(("Reweighed", 40m), (answers[0].Text("kind"), answers[0].Kg("kg")));
        Assert.Equal(("Kept", 42m, "Cân lại trước mặt thương lái, đúng 42 kg"), (answers[1].Text("kind"), answers[1].Kg("kg"), answers[1].Text("note")));
        Assert.Equal("AwaitingTrader", (await buyer.Client.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items")[0].Text("stage"));

        var agreed = await (await AgreeAsync(buyer.Client, lotId, answered)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(("Agreed", 82m), (agreed.Text("stage"), agreed.GetProperty("agreement").Kg("agreedKg")));

        var notices = (await Sales.PurchaseRequestTestKit.NotificationRowsAsync(factory, lotId)).Where(n => n.Channel == Domain.Enums.NotificationChannel.InApp).Select(n => n.Type).ToList();
        Assert.Equal(2, notices.Count(t => t == "HARVEST_WEIGHING_SENT"));
        Assert.Contains("HARVEST_WEIGHING_DISPUTED", notices);
        Assert.Contains("HARVEST_WEIGHING_AGREED", notices);
    }
}
