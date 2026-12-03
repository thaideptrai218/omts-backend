using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>A harvest plan serves several sales orders, also once a line has its lot; taking an order off frees its sheets, on SQL Server (decision of 03/12/2026).</summary>
public class HarvestPlanOrdersSqlServerTests
{
    private const string Route = "/api/harvest-plans";

    private static async Task<Guid> RaftWithCycleAsync(HttpClient owner, Guid zoneId)
    {
        var raftId = (await owner.CreateRaftAsync(zoneId)).Id();
        await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)));
        return raftId;
    }

    /// <summary>An open order of a new customer, written straight to the tables: making one has its own tests.</summary>
    private static async Task<Guid> OrderAsync(FarmingSqlServerHost host)
    {
        var order = new SalesOrder
        {
            Code = $"DH-{NewCode()}", OrderedAt = DateTimeOffset.UtcNow, OrderDate = Today, ReceivedByAccountId = host.Owner.Account.Id, CreatedByAccountId = host.Owner.Account.Id,
            Customer = new Customer { Code = $"KH-{NewCode()}", Name = "Khách An", CooperativeId = host.CooperativeId },
        };
        await host.UseDbAsync(db => db.SalesOrders.Add(order));
        return order.Id;
    }

    private static object Line(Guid raftId, Guid? id = null) => new { id, raftId, expectedCageCount = 2 };

    private static Dictionary<string, object?> Body(Guid[] orders, string? rowVersion, params object[] lines) => new()
    {
        ["plannedAt"] = DateTimeOffset.UtcNow.AddDays(1), ["salesOrderIds"] = orders, ["lines"] = lines, ["rowVersion"] = rowVersion,
    };

    private static async Task<JsonElement> PlanAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal((expected, string.Empty), (response.StatusCode, response.StatusCode == expected ? string.Empty : await response.Content.ReadAsStringAsync()));
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("plan");
    }

    /// <summary>A plan of two lines that serves the orders, and the lot of the first line with one sheet per order, written straight to the tables: recording one has its own tests.</summary>
    private static async Task<(JsonElement Plan, Guid LotId, Guid HarvestedRaft, Guid OpenRaft, Guid OpenLine)> PlanWithLotAsync(FarmingSqlServerHost host, params Guid[] orders)
    {
        var owner = host.Owner.Client;
        var zoneId = (await owner.CreateZoneAsync()).Id();
        var (harvested, open) = (await RaftWithCycleAsync(owner, zoneId), await RaftWithCycleAsync(owner, zoneId));
        var plan = await PlanAsync(await owner.PostAsJsonAsync(Route, Body(orders, null, Line(harvested), Line(open))), HttpStatusCode.Created);
        var lines = plan.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("raftId").GetGuid(), l => l.Id());
        var lot = new HarvestLot
        {
            LotCode = $"TH-{NewCode()}", RaftId = harvested, HarvestedAt = DateTimeOffset.UtcNow.AddHours(-1), HarvestDate = Today,
            CageCount = 2m, KgPerCage = 40m, EstimatedKg = 80m, RecordedByAccountId = host.Owner.Account.Id, HarvestPlanLineId = lines[harvested],
        };
        await host.UseDbAsync(db =>
        {
            db.HarvestPlans.Single(p => p.Id == plan.Id()).StatusId = StatusIds.HarvestPlan.Harvesting;
            lot.CycleId = db.CultivationCycles.Single(c => c.RaftId == harvested).Id;
            foreach (var order in orders)
            {
                LotSheetFactory.Next(lot, null).SalesOrderId = order;
            }

            db.HarvestLots.Add(lot);
        });
        return (plan, lot.Id, harvested, open, lines[open]);
    }

    [SqlServerFact]
    public async Task A_plan_takes_several_orders_and_another_order_once_it_has_a_lot()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var (first, second, third) = (await OrderAsync(host), await OrderAsync(host), await OrderAsync(host));
        var (plan, _, harvested, open, openLine) = await PlanWithLotAsync(host, first, second);
        Assert.Equal(2, plan.GetProperty("orders").GetArrayLength());
        var rowVersion = (await owner.GetFromJsonAsync<JsonElement>($"{Route}/{plan.Id()}")).Text("rowVersion");
        var lines = plan.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("raftId").GetGuid(), l => l.Id());

        var changed = await PlanAsync(
            await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body([first, second, third], rowVersion, Line(harvested, lines[harvested]), Line(open, openLine))), HttpStatusCode.OK);

        Assert.Equal(3, changed.GetProperty("orders").GetArrayLength());
    }

    [SqlServerFact]
    public async Task An_order_taken_off_a_plan_frees_its_sheets_on_the_lots_of_the_plan()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var (first, second) = (await OrderAsync(host), await OrderAsync(host));
        var (plan, lotId, harvested, open, openLine) = await PlanWithLotAsync(host, first, second);
        var lines = plan.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("raftId").GetGuid(), l => l.Id());
        var rowVersion = (await owner.GetFromJsonAsync<JsonElement>($"{Route}/{plan.Id()}")).Text("rowVersion");

        var kept = await PlanAsync(
            await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body([first], rowVersion, Line(harvested, lines[harvested]), Line(open, openLine))), HttpStatusCode.OK);

        Assert.Equal(first, Assert.Single(kept.GetProperty("orders").EnumerateArray()).Id());
        IReadOnlyList<Guid?> orders = [];
        await host.UseDbAsync(db => orders = [.. db.HarvestLotWeighingSheets.Where(s => s.LotId == lotId).OrderBy(s => s.Number).Select(s => s.SalesOrderId)]);
        Assert.Equal(new Guid?[] { first, null }, orders);
    }
}
