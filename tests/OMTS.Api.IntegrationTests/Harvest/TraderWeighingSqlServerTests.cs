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
        var weighed = (await lot.TraderSheetAsync()).GetProperty("disputes")[0].GetProperty("answer");
        Assert.Equal(("Reweighed", 39.5m), (weighed.Text("kind"), weighed.GetProperty("kg").GetDecimal()));

        (await lot.Trader.PostAsJsonAsync(lot.Mine("agree"), new { rowVersion = (await lot.TraderSheetAsync()).Text("rowVersion") })).EnsureSuccessStatusCode();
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
        (await lot.Trader.PostAsJsonAsync(lot.Mine("cages"), new { kg = 40m, number = 4 })).EnsureSuccessStatusCode();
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
}
