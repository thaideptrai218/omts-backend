using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>The weighing sent back and forth with the trader on SQL Server (owner decisions of 02/12 and 03/12/2026): cages reported and answered, the lots the list shows as reported, the matching, closing and reopening of a sheet.</summary>
public class TraderWeighingSqlServerTests
{
    private sealed record TraderLot(HttpClient Owner, HttpClient Trader, Guid LotId, Guid SheetId, Guid ZoneId)
    {
        public string Sheet(string? action = null) => $"/api/harvest-lots/{LotId}/sheets/{SheetId}{(action is null ? "" : "/" + action)}";

        public async Task<HttpResponseMessage> CloseAsync(bool onBehalf = false, string? reason = null) =>
            await Owner.PostAsJsonAsync(Sheet("weighing/close"), new { rowVersion = (await SheetAsync()).Text("rowVersion"), onBehalf, reason });

        public async Task<HttpResponseMessage> ReopenAsync(string? reason) =>
            await Owner.PostAsJsonAsync(Sheet("weighing/reopen"), new { rowVersion = (await SheetAsync()).Text("rowVersion"), reason });

        public Task<HttpResponseMessage> TraderCageAsync(int number, decimal kg) => Trader.PostAsJsonAsync(Mine("cages"), new { kg, number });

        public async Task<HttpResponseMessage> TraderFixAsync(int number, decimal kg) =>
            await Trader.PutAsJsonAsync($"{Mine("cages")}/{(await TraderSheetAsync()).GetProperty("traderCages").EnumerateArray().Single(c => c.GetProperty("number").GetInt32() == number).Id()}", new { kg });

        public async Task<HttpResponseMessage> AgreeAsync() => await Trader.PostAsJsonAsync(Mine("agree"), new { rowVersion = (await TraderSheetAsync()).Text("rowVersion") });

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

    /// <summary>A lot of 2 cages (or of <paramref name="harvested"/>) whose harvest plan serves an order of a trader, written straight to the tables: the plan and its staffing have their own tests.</summary>
    private static async Task<TraderLot> TraderLotAsync(FarmingSqlServerHost host, decimal harvested = 2m)
    {
        var owner = host.Owner.Client;
        var zoneId = (await owner.CreateZoneAsync()).Id();
        var raftId = (await owner.CreateRaftAsync(zoneId)).Id();
        var cycleId = (await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)))).Id();
        var account = await host.Api.AddAccountAsync(NewCode(), Password, SubjectType.Trader);
        await host.UseDbAsync(db =>
        {
            var trader = db.Accounts.Single(x => x.Id == account.Id);
            (trader.PhoneNumber, trader.PhoneVerifiedAt) = (NewPhone(), DateTimeOffset.UtcNow);
        });
        var lot = new HarvestLot
        {
            LotCode = $"TH-{NewCode()}", RaftId = raftId, CycleId = cycleId, HarvestedAt = DateTimeOffset.UtcNow.AddHours(-1), HarvestDate = Today, CageCount = harvested, KgPerCage = 40m, EstimatedKg = harvested * 40m,
            RecordedByAccountId = host.Owner.Account.Id,
        };
        var plan = new HarvestPlan { Code = $"KHT-{NewCode()}", PlannedAt = DateTimeOffset.UtcNow, PlannedDate = Today, CreatedByAccountId = host.Owner.Account.Id, StatusId = StatusIds.HarvestPlan.Harvesting };
        plan.Lines.Add(new HarvestPlanLine { LineNumber = 1, RaftId = raftId, Lot = lot });
        var order = new SalesOrder
        {
            Code = $"DH-{NewCode()}", OrderedAt = DateTimeOffset.UtcNow, OrderDate = Today, ReceivedByAccountId = host.Owner.Account.Id, CreatedByAccountId = host.Owner.Account.Id,
            Customer = new Customer { Code = $"KH-{NewCode()}", Name = "Thương lái An", CooperativeId = host.CooperativeId, AccountId = account.Id },
        };
        plan.Orders.Add(new SalesOrderHarvestPlan { Order = order });
        var sheet = LotSheetFactory.Next(lot, order);
        await host.UseDbAsync(db => db.HarvestPlans.Add(plan));
        return new TraderLot(owner, await host.LoginAsync(account.Username), lot.Id, sheet.Id, zoneId);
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
        (await lot.TraderCageAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.TraderCageAsync(2, 40m)).EnsureSuccessStatusCode();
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
        (await lot.TraderFixAsync(2, 39.5m)).EnsureSuccessStatusCode();        (await lot.AgreeAsync()).EnsureSuccessStatusCode();
        Assert.Equal("Agreed", Assert.Single(await lot.ListedAsync("disputed=false")).Text("weighingStage"));
    }

    [SqlServerFact]
    public async Task Cages_are_weighed_by_number_on_both_sides_and_one_taken_off_after_a_report_needs_a_reason()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host, harvested: 4m);
        foreach (var (number, kg) in new[] { (1, 41m), (2, 40m), (3, 42m) })
        {
            (await lot.WeighCageAsync(number, kg)).EnsureSuccessStatusCode();
        }

        // The trader weighs the cages the cooperative weighed, and one only they weighed, by its number.
        foreach (var (number, kg) in new[] { (1, 41m), (2, 40m), (3, 30m), (4, 40m) })
        {
            (await lot.TraderCageAsync(number, kg)).EnsureSuccessStatusCode();
        }

        (await lot.SendAsync()).EnsureSuccessStatusCode();
        var notice = await host.QueryAsync(db => db.Notifications.OrderByDescending(n => n.CreatedAt).FirstAsync(n => n.RelatedRecordId == lot.SheetId));
        Assert.Contains("thiếu 1 lồng so với lúc thu", notice.Body!, StringComparison.Ordinal);

        // The trader reports a cage the cooperative weighed, and one only the trader weighed.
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
    public async Task The_trader_sees_no_kg_before_finishing_agrees_only_once_every_cage_matches_and_a_closed_sheet_changes_no_more()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        (await lot.WeighCageAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.WeighCageAsync(2, 40m)).EnsureSuccessStatusCode();
        Assert.Equal("WEIGHING_NOT_COMPLETED", (await (await lot.CloseAsync(true, "Mất điện thoại")).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        (await lot.SendAsync()).EnsureSuccessStatusCode();

        var hidden = await lot.TraderSheetAsync();
        Assert.True(hidden.GetProperty("cooperativeKgHidden").GetBoolean());
        Assert.All(hidden.GetProperty("cages").EnumerateArray(), c => Assert.Equal(JsonValueKind.Null, c.GetProperty("kg").ValueKind));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (hidden.GetProperty("weighedKg").ValueKind, hidden.GetProperty("cagesKg").ValueKind));
        var row = (await lot.Trader.GetFromJsonAsync<JsonElement>("/api/me/weighings")).GetProperty("items")[0];
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (row.GetProperty("weighedKg").ValueKind, row.GetProperty("cagesKg").ValueKind));
        var sent = await host.QueryAsync(db => db.Notifications.FirstAsync(n => n.RelatedRecordId == lot.SheetId));
        Assert.DoesNotContain("kg", sent.Body!, StringComparison.Ordinal);
        Assert.Equal("TRADER_NOT_FINISHED", (await (await lot.AgreeAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        Assert.Equal("TRADER_NOT_FINISHED", (await (await lot.ReportAsync(new { number = 1, kg = 40m })).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));

        // A wrong kg is not given away while a cage is still missing; once finished, the cages that differ are named.
        (await lot.TraderCageAsync(1, 10m)).EnsureSuccessStatusCode();
        Assert.Equal([2], (await lot.TraderSheetAsync()).GetProperty("mismatchedCages").EnumerateArray().Select(n => n.GetInt32()));
        (await lot.TraderCageAsync(2, 40m)).EnsureSuccessStatusCode();
        var shown = await lot.TraderSheetAsync();
        Assert.False(shown.GetProperty("cooperativeKgHidden").GetBoolean());
        Assert.Equal(81m, shown.GetProperty("weighedKg").GetDecimal());
        Assert.Equal("CAGES_NOT_MATCHING", (await (await lot.AgreeAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        Assert.Equal("CAGES_NOT_MATCHING", (await (await lot.CloseAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        (await lot.TraderFixAsync(1, 41m)).EnsureSuccessStatusCode();
        Assert.Equal("WEIGHING_NOT_AGREED", (await (await lot.CloseAsync()).ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        (await lot.AgreeAsync()).EnsureSuccessStatusCode();

        // Correcting a cage of either side withdraws the agreement.
        (await lot.TraderFixAsync(1, 41.5m)).EnsureSuccessStatusCode();
        Assert.True((await lot.SheetAsync()).GetProperty("needsAgreement").GetBoolean());
        (await lot.TraderFixAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.AgreeAsync()).EnsureSuccessStatusCode();
        Assert.True((await lot.SheetAsync()).GetProperty("canClose").GetBoolean());
        var manager = await host.StaffInZoneAsync(lot.ZoneId);
        var refused = await manager.Client.PostAsJsonAsync(lot.Sheet("weighing/close"), new { rowVersion = (await lot.SheetAsync()).Text("rowVersion") });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var closed = await (await lot.CloseAsync()).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, closed.GetProperty("closure").GetProperty("onBehalfReason").ValueKind);
        Assert.False(closed.GetProperty("canEdit").GetBoolean());

        var cageId = closed.GetProperty("cages")[0].Id();
        foreach (var attempt in new[]
        {
            await lot.TraderFixAsync(1, 40m), await lot.Owner.DeleteAsync($"{lot.Sheet("cages")}/{cageId}"), await lot.Owner.PutAsJsonAsync($"{lot.Sheet("cages")}/{cageId}", new { kg = 39m }),
            await lot.SendAsync(), await lot.Owner.PostAsJsonAsync($"/api/harvest-lots/{lot.LotId}/remove", new { reason = "Ghi nhầm", rowVersion = (await lot.Owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/{lot.LotId}")).Text("rowVersion") }),
        })
        {
            Assert.Equal("WEIGHING_LOCKED", (await attempt.ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await lot.ReopenAsync(null)).StatusCode);
        var reopened = await (await lot.ReopenAsync("Ghi nhầm")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (reopened.GetProperty("closure").ValueKind, reopened.GetProperty("agreement").ValueKind));
        (await lot.TraderFixAsync(1, 40m)).EnsureSuccessStatusCode();
        var types = await host.QueryAsync(db => db.Notifications.Where(n => n.RelatedRecordId == lot.SheetId).Select(n => n.Type).ToListAsync());
        Assert.Contains("HARVEST_WEIGHING_CLOSED", types);
        Assert.Contains("HARVEST_WEIGHING_REOPENED", types);
    }

    [SqlServerFact]
    public async Task The_owner_closes_on_behalf_with_a_reason_which_closes_the_waiting_report_and_shows_the_trader_the_kg()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        (await lot.WeighCageAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        (await lot.TraderCageAsync(1, 40m)).EnsureSuccessStatusCode();
        (await lot.ReportAsync(new { number = 1, kg = 40m })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await lot.CloseAsync(true)).StatusCode);

        var closed = await (await lot.CloseAsync(true, "Thương lái về sớm")).ReadAsync(HttpStatusCode.OK);

        Assert.Equal("Thương lái về sớm", closed.GetProperty("closure").Text("onBehalfReason"));
        Assert.Equal(JsonValueKind.Object, closed.GetProperty("disputes")[0].GetProperty("answer").ValueKind);
        var mine = await lot.TraderSheetAsync();
        Assert.Equal((false, 41m, false), (mine.GetProperty("cooperativeKgHidden").GetBoolean(), mine.GetProperty("weighedKg").GetDecimal(), mine.GetProperty("canAgree").GetBoolean()));
        Assert.Equal("Agreed", Assert.Single(await lot.ListedAsync("disputed=false")).Text("weighingStage"));
        var change = await lot.Owner.PutAsJsonAsync(lot.Sheet("order"), new { salesOrderId = (Guid?)null, rowVersion = closed.Text("rowVersion") });
        Assert.Equal("WEIGHING_LOCKED", (await change.ReadAsync(HttpStatusCode.Conflict)).Text("reasonCode"));
    }

    [SqlServerFact]
    public async Task The_migration_closes_the_sheets_already_agreed_at_their_weighing()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        var at = DateTimeOffset.UtcNow;
        await host.UseDbAsync(db =>
        {
            var sheet = db.HarvestLotWeighingSheets.Single(x => x.Id == lot.SheetId);
            (sheet.WeighedKg, sheet.WeighedAt, sheet.WeighedOn) = (81m, at, Today);
            (sheet.WeighingAgreedAt, sheet.WeighingAgreedKg, sheet.WeighingAgreedFor) = (at, 81m, at);
        });

        await using (var db = host.Database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            var mine = all.FindIndex(m => m.EndsWith("_HarvestSheetWeighingClosing", StringComparison.Ordinal));
            await db.GetService<IMigrator>().MigrateAsync(all[mine - 1]);
            await db.GetService<IMigrator>().MigrateAsync();
        }

        var closedAt = await host.QueryAsync(db => db.HarvestLotWeighingSheets.Where(x => x.Id == lot.SheetId).Select(x => x.WeighingClosedAt).SingleAsync());
        Assert.Equal(at, closedAt);
    }

    [SqlServerFact]
    public async Task A_zone_manager_sees_no_weighing_sheet_of_a_lot_and_does_not_weigh_it()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var lot = await TraderLotAsync(host);
        (await lot.WeighCageAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.SendAsync()).EnsureSuccessStatusCode();
        var manager = (await host.StaffInZoneAsync(lot.ZoneId)).Client;
        (await lot.TraderCageAsync(1, 41m)).EnsureSuccessStatusCode();
        (await lot.AgreeAsync()).EnsureSuccessStatusCode();

        foreach (var attempt in new[]
        {
            await manager.GetAsync(lot.Sheet("cages")), await manager.GetAsync($"/api/harvest-lots/{lot.LotId}/sheets"), await manager.PostAsJsonAsync(lot.Sheet("cages"), new { kg = 40m }),
            await manager.PostAsJsonAsync($"/api/harvest-lots/{lot.LotId}/sheets", new { }),
        })
        {
            Assert.Equal("OWNER_ONLY", (await attempt.ReadAsync(HttpStatusCode.Forbidden)).Text("reasonCode"));
        }

        var listed = (await manager.GetFromJsonAsync<JsonElement>("/api/harvest-lots?pageSize=100")).GetProperty("items")[0];
        Assert.Equal((JsonValueKind.Null, 0, 41m), (listed.GetProperty("weighingStage").ValueKind, listed.GetProperty("sheetCount").GetInt32(), listed.GetProperty("weighedKg").GetDecimal()));
        var history = await manager.GetStringAsync($"/api/harvest-lots/{lot.LotId}/history");
        Assert.Contains("Weighed", history, StringComparison.Ordinal);
        Assert.DoesNotContain("WeighingAgreed", history, StringComparison.Ordinal);
        Assert.Contains("WeighingAgreed", await lot.Owner.GetStringAsync($"/api/harvest-lots/{lot.LotId}/history"), StringComparison.Ordinal);
        Assert.DoesNotContain("SheetKg", history, StringComparison.Ordinal);
        var told = await host.QueryAsync(db => db.Notifications.Where(n => n.Type == "HARVEST_WEIGHING_AGREED").Select(n => n.RecipientAccountId).Distinct().ToListAsync());
        Assert.Equal([host.Owner.Account.Id], told.Select(id => id!.Value));
    }
}
