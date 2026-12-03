using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>The weighing sent back and forth with the trader on SQL Server (owner decision of 02/12/2026): cages over and under the count of the harvest, and the lots the list shows as reported.</summary>
public class TraderWeighingSqlServerTests
{
    private sealed record TraderLot(HttpClient Owner, HttpClient Trader, Guid LotId)
    {
        public string Mine(string? action = null) => $"/api/me/weighings/{LotId}{(action is null ? "" : "/" + action)}";

        public Task<JsonElement> SheetAsync() => Owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/{LotId}/cages");

        public Task<JsonElement> TraderSheetAsync() => Trader.GetFromJsonAsync<JsonElement>(Mine());

        public Task<HttpResponseMessage> WeighCageAsync(int number, decimal kg) => Owner.PostAsJsonAsync($"/api/harvest-lots/{LotId}/cages", new { kg, number });

        public async Task TraderWeighsAsync(params (int Number, decimal Kg)[] cages)
        {
            foreach (var (number, kg) in cages)
            {
                (await Trader.PostAsJsonAsync(Mine("cages"), new { kg, number })).EnsureSuccessStatusCode();
            }
        }

        public async Task<HttpResponseMessage> AgreeAsync() => await Trader.PostAsJsonAsync(Mine("agree"), new { rowVersion = (await TraderSheetAsync()).Text("rowVersion") });

        public async Task<HttpResponseMessage> CloseAsync(bool onBehalf = false, string? reason = null) =>
            await Owner.PostAsJsonAsync($"/api/harvest-lots/{LotId}/weighing/close", new { rowVersion = (await SheetAsync()).Text("rowVersion"), onBehalf, reason });

        public async Task<HttpResponseMessage> ReopenAsync(string reason) =>
            await Owner.PostAsJsonAsync($"/api/harvest-lots/{LotId}/weighing/reopen", new { rowVersion = (await SheetAsync()).Text("rowVersion"), reason });

        public async Task<HttpResponseMessage> SendAsync(params object[] answers) =>
            await Owner.PostAsJsonAsync($"/api/harvest-lots/{LotId}/weigh", new { rowVersion = (await SheetAsync()).Text("rowVersion"), answers });

        public async Task<HttpResponseMessage> ReportAsync(params object[] cages) =>
            await Trader.PostAsJsonAsync(Mine("dispute"), new { rowVersion = (await TraderSheetAsync()).Text("rowVersion"), cages });

        public async Task<IReadOnlyList<JsonElement>> ListedAsync(string query) =>
            [.. (await Owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots?pageSize=100&{query}")).GetProperty("items").EnumerateArray()];
    }

    /// <summary>A lot of 2 cages whose harvest plan serves an order of a trader, written straight to the tables: the plan and its staffing have their own tests.</summary>
    private static async Task<TraderLot> TraderLotAsync(FarmingSqlServerHost host)
    {
        var owner = host.Owner.Client;
        var raftId = (await owner.CreateRaftAsync((await owner.CreateZoneAsync()).Id())).Id();
        var cycleId = (await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)))).Id();
        var account = await host.Api.AddAccountAsync(NewCode(), Password, SubjectType.Trader);
        await host.UseDbAsync(db =>
        {
            var trader = db.Accounts.Single(x => x.Id == account.Id);
            (trader.PhoneNumber, trader.PhoneVerifiedAt) = (NewPhone(), DateTimeOffset.UtcNow);
        });
        var lot = new HarvestLot
        {
            LotCode = $"TH-{NewCode()}", RaftId = raftId, CycleId = cycleId, HarvestedAt = DateTimeOffset.UtcNow.AddHours(-1), HarvestDate = Today, CageCount = 2m, KgPerCage = 40m, EstimatedKg = 80m,
            RecordedByAccountId = host.Owner.Account.Id,
        };
        var plan = new HarvestPlan { Code = $"KHT-{NewCode()}", PlannedAt = DateTimeOffset.UtcNow, PlannedDate = Today, CreatedByAccountId = host.Owner.Account.Id, StatusId = StatusIds.HarvestPlan.Harvesting };
        plan.Lines.Add(new HarvestPlanLine { LineNumber = 1, RaftId = raftId, Lot = lot });
        plan.Orders.Add(new SalesOrderHarvestPlan
        {
            Order = new SalesOrder
            {
                Code = $"DH-{NewCode()}", OrderedAt = DateTimeOffset.UtcNow, OrderDate = Today, ReceivedByAccountId = host.Owner.Account.Id, CreatedByAccountId = host.Owner.Account.Id,
                Customer = new Customer { Code = $"KH-{NewCode()}", Name = "Thương lái An", CooperativeId = host.CooperativeId, AccountId = account.Id },
            },
        });
        await host.UseDbAsync(db => db.HarvestPlans.Add(plan));
        return new TraderLot(owner, await host.LoginAsync(account.Username), lot.Id);
    }

    [SqlServerFact]
    public async Task A_cage_left_out_is_reported_and_weighed_or_explained_and_the_list_shows_the_lot_until_then()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        Assert.Equal("Weighing", Assert.Single(await lot.ListedAsync("disputed=false")).Text("weighingStage"));

        // One cage of the two is weighed: the weighing still goes to the trader, who reports the cage left out. A cage neither counted nor weighed cannot be reported.
        (await lot.WeighCageAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        Assert.Equal("AwaitingTrader", Assert.Single(await lot.ListedAsync("disputed=false")).Text("weighingStage"));
        await lot.TraderWeighsAsync((1, 41m));
        var unknown = await (await lot.ReportAsync(new { number = 3, kg = 40m })).ReadAsync(HttpStatusCode.BadRequest);
        Assert.Equal("Cage 3", unknown.Text("field"));
        var reported = (await (await lot.ReportAsync(new { number = 2, kg = 40m, note = "Lồng 2 có hàu" })).ReadAsync(HttpStatusCode.OK)).GetProperty("disputes")[0];
        Assert.Equal((2, 0m, 40m), (reported.GetProperty("cageNumber").GetInt32(), reported.GetProperty("cooperativeKg").GetDecimal(), reported.GetProperty("traderKg").GetDecimal()));
        Assert.Equal("AwaitingCooperative", Assert.Single(await lot.ListedAsync("disputed=true")).Text("weighingStage"));
        Assert.Empty(await lot.ListedAsync("disputed=false"));

        // Left out without a reason is no answer; with one it is kept at nothing, and the trader may report it again.
        Assert.Equal("Cage 2 answer", (await (await lot.SendAsync()).ReadAsync(HttpStatusCode.BadRequest)).Text("field"));
        (await lot.SendAsync(new { cageNumber = 2, note = "Lồng rách, không có hàu" })).EnsureSuccessStatusCode();
        var kept = (await lot.TraderSheetAsync()).GetProperty("disputes")[0].GetProperty("answer");
        Assert.Equal(("Kept", 0m), (kept.Text("kind"), kept.GetProperty("kg").GetDecimal()));
        Assert.Empty(await lot.ListedAsync("disputed=true"));

        (await lot.ReportAsync(new { number = 2, kg = 40m })).EnsureSuccessStatusCode();
        (await lot.WeighCageAsync(2, 39.5m)).EnsureSuccessStatusCode();
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        await lot.TraderWeighsAsync((2, 39.5m));
        var weighed = (await lot.TraderSheetAsync()).GetProperty("disputes")[0].GetProperty("answer");
        Assert.Equal(("Reweighed", 39.5m), (weighed.Text("kind"), weighed.GetProperty("kg").GetDecimal()));

        (await lot.AgreeAsync()).EnsureSuccessStatusCode();
        Assert.Equal("Agreed", Assert.Single(await lot.ListedAsync("disputed=false")).Text("weighingStage"));
    }

    [SqlServerFact]
    public async Task Cages_over_the_count_are_weighed_by_number_on_both_sides_and_one_taken_off_after_a_report_needs_a_reason()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        foreach (var (number, kg) in new[] { (1, 41m), (2, 40m), (3, 42m) })
        {
            (await lot.WeighCageAsync(number, kg)).EnsureSuccessStatusCode();
        }

        // With every slot weighed a cage over the count is taken only by its number.
        var full = await (await lot.Owner.PostAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages", new { kg = 40m })).ReadAsync(HttpStatusCode.BadRequest);
        Assert.Equal("Cages", full.Text("field"));
        await lot.TraderWeighsAsync((1, 41m), (2, 40m), (3, 30m), (4, 40m));
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        var notice = await host.QueryAsync(db => db.Notifications.OrderByDescending(n => n.CreatedAt).FirstAsync(n => n.RelatedRecordId == lot.LotId));
        Assert.Contains("thừa 1 lồng: 3 so với lúc thu", notice.Body!, StringComparison.Ordinal);

        // The trader reports a cage over the count the cooperative weighed, and one only the trader weighed.
        (await lot.ReportAsync(new { number = 3, kg = 30m }, new { number = 4, kg = 40m })).EnsureSuccessStatusCode();
        var third = (await lot.SheetAsync()).GetProperty("cages").EnumerateArray().Single(c => c.GetProperty("number").GetInt32() == 3).Id();
        (await lot.Owner.DeleteAsync($"/api/harvest-lots/{lot.LotId}/cages/{third}")).EnsureSuccessStatusCode();
        (await lot.WeighCageAsync(4, 40m)).EnsureSuccessStatusCode();
        Assert.Equal("Cage 3 answer", (await (await lot.SendAsync()).ReadAsync(HttpStatusCode.BadRequest)).Text("field"));
        (await lot.SendAsync(new { cageNumber = 3, note = "Cân nhầm lồng của lô khác" })).EnsureSuccessStatusCode();

        var answers = (await lot.TraderSheetAsync()).GetProperty("disputes").EnumerateArray()
            .Select(d => (d.GetProperty("cageNumber").GetInt32(), d.GetProperty("answer").Text("kind"), d.GetProperty("answer").GetProperty("kg").GetDecimal()));
        Assert.Equal([(3, "Reweighed", 0m), (4, "Reweighed", 40m)], answers.Order());
        Assert.Equal(121m, (await lot.SheetAsync()).GetProperty("weighedKg").GetDecimal());
    }

    [SqlServerFact]
    public async Task Both_sides_correct_until_every_cage_matches_then_the_trader_agrees_and_the_owner_closes_and_locks()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        (await lot.WeighCageAsync(1, 30m)).EnsureSuccessStatusCode();
        (await lot.WeighCageAsync(2, 40m)).EnsureSuccessStatusCode();
        (await lot.SendAsync()).EnsureSuccessStatusCode();

        // The trader has weighed one cage of the two: no kg of the cooperative reaches them, on the sheet, the list or the notice.
        await lot.TraderWeighsAsync((1, 32m));
        var hidden = await lot.TraderSheetAsync();
        Assert.True(hidden.GetProperty("cooperativeKgHidden").GetBoolean());
        Assert.All(hidden.GetProperty("cages").EnumerateArray(), c => Assert.Equal(JsonValueKind.Null, c.GetProperty("kg").ValueKind));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, 0), (hidden.GetProperty("cagesKg").ValueKind, hidden.GetProperty("weighedKg").ValueKind, hidden.GetProperty("mismatchedCages").GetArrayLength()));
        var row = (await lot.Trader.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items")[0];
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (row.GetProperty("cagesKg").ValueKind, row.GetProperty("weighedKg").ValueKind));
        var notice = await host.QueryAsync(db => db.Notifications.OrderByDescending(n => n.CreatedAt).FirstAsync(n => n.RelatedRecordId == lot.LotId));
        Assert.DoesNotContain("kg", notice.Body!, StringComparison.Ordinal);
        Assert.Equal("TRADER_NOT_FINISHED", (await (await lot.AgreeAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        Assert.Equal("TRADER_NOT_FINISHED", (await (await lot.ReportAsync(new { number = 1, kg = 32m })).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));

        // Finished: the kg show, cage 1 differs and neither side can go on. Either side may be the one that typed wrong.
        await lot.TraderWeighsAsync((2, 41m));
        var shown = await lot.TraderSheetAsync();
        Assert.False(shown.GetProperty("cooperativeKgHidden").GetBoolean());
        Assert.Equal([1, 2], shown.GetProperty("mismatchedCages").EnumerateArray().Select(n => n.GetInt32()));
        Assert.False(shown.GetProperty("canAgree").GetBoolean());
        Assert.Equal("CAGES_NOT_MATCHING", (await (await lot.AgreeAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        var first = (await lot.SheetAsync()).GetProperty("cages")[0].Id();
        (await lot.Owner.PutAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages/{first}", new { kg = 32m })).EnsureSuccessStatusCode();
        var second = (await lot.TraderSheetAsync()).GetProperty("traderCages")[1].Id();
        (await lot.Trader.PutAsJsonAsync(lot.Mine($"cages/{second}"), new { kg = 40m })).EnsureSuccessStatusCode();
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        Assert.Equal("WEIGHING_NOT_AGREED", (await (await lot.CloseAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        (await lot.AgreeAsync()).EnsureSuccessStatusCode();
        Assert.True((await lot.SheetAsync()).GetProperty("canClose").GetBoolean());

        // A correction that keeps the total withdraws the agreement: the hole the total alone left.
        (await lot.Owner.PutAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages/{first}", new { kg = 31m })).EnsureSuccessStatusCode();
        var two = (await lot.SheetAsync()).GetProperty("cages")[1].Id();
        (await lot.Owner.PutAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages/{two}", new { kg = 41m })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await lot.SheetAsync()).GetProperty("agreement").ValueKind);
        Assert.Equal("CAGES_NOT_MATCHING", (await (await lot.CloseAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        (await lot.Owner.PutAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages/{first}", new { kg = 32m })).EnsureSuccessStatusCode();
        (await lot.Owner.PutAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages/{two}", new { kg = 40m })).EnsureSuccessStatusCode();
        (await lot.AgreeAsync()).EnsureSuccessStatusCode();
        (await lot.CloseAsync()).EnsureSuccessStatusCode();

        // Closed: locked on both sides and for completing again.
        Assert.Equal("WEIGHING_LOCKED", (await (await lot.WeighCageAsync(3, 10m)).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        Assert.Equal("WEIGHING_LOCKED", (await (await lot.Trader.DeleteAsync(lot.Mine($"cages/{second}"))).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        Assert.Equal("WEIGHING_LOCKED", (await (await lot.SendAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));

        // Reopened with a reason: the agreement is gone; for a trader who cannot go on the Owner closes on their behalf, with a reason the trader is told.
        Assert.Equal("Reason", (await (await lot.ReopenAsync(" ")).ReadAsync(HttpStatusCode.BadRequest)).Text("field"));
        (await lot.ReopenAsync("Cân nhầm lồng 2")).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await lot.SheetAsync()).GetProperty("agreement").ValueKind);
        (await lot.Owner.PutAsJsonAsync($"/api/harvest-lots/{lot.LotId}/cages/{two}", new { kg = 39m })).EnsureSuccessStatusCode();
        Assert.Equal("WEIGHING_NOT_COMPLETED", (await (await lot.CloseAsync(true, "Thương lái hết pin")).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        Assert.Equal("Reason", (await (await lot.CloseAsync(true)).ReadAsync(HttpStatusCode.BadRequest)).Text("field"));
        var closed = await (await lot.CloseAsync(true, "Thương lái hết pin")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal("Thương lái hết pin", closed.GetProperty("closure").Text("onBehalfReason"));
        var told = await host.QueryAsync(db => db.Notifications.OrderByDescending(n => n.CreatedAt).FirstAsync(n => n.RelatedRecordId == lot.LotId));
        Assert.Contains("Thương lái hết pin", told.Body!, StringComparison.Ordinal);
        Assert.False((await lot.TraderSheetAsync()).GetProperty("cooperativeKgHidden").GetBoolean());
    }

    [SqlServerFact]
    public async Task Cages_saved_by_both_sides_at_once_are_all_kept()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        var saves = Enumerable.Range(1, 8).SelectMany(n => new[] { lot.WeighCageAsync(n, 40m), lot.Trader.PostAsJsonAsync(lot.Mine("cages"), new { kg = 40m, number = n }) });
        Assert.All(await Task.WhenAll(saves), answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        var sheet = await lot.SheetAsync();
        Assert.Equal((8, 8), (sheet.GetProperty("cages").GetArrayLength(), sheet.GetProperty("traderCages").GetArrayLength()));
    }
}
