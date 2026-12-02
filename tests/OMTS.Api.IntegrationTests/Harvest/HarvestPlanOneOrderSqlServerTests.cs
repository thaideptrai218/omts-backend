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
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>A harvest plan serves exactly one sales order, and takes no other one once a line has its lot (decision of 02/12/2026), on SQL Server.</summary>
public class HarvestPlanOneOrderSqlServerTests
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

    private static async Task<JsonElement> RefusedAsync(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((code, "SalesOrderIds"), (problem.Text("code"), problem.Text("field")));
        return problem;
    }

    private static async Task<JsonElement> PlanAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal((expected, string.Empty), (response.StatusCode, response.StatusCode == expected ? string.Empty : await response.Content.ReadAsStringAsync()));
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("plan");
    }

    [SqlServerFact]
    public async Task A_plan_is_made_for_exactly_one_order()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var raftId = await RaftWithCycleAsync(owner, (await owner.CreateZoneAsync()).Id());
        var (first, second) = (await OrderAsync(host), await OrderAsync(host));

        await RefusedAsync(await owner.PostAsJsonAsync(Route, Body([], null, Line(raftId))), "MSG-PLAN-07");
        await RefusedAsync(await owner.PostAsJsonAsync(Route, Body([first, second], null, Line(raftId))), "MSG-PLAN-07");
        var plan = await PlanAsync(await owner.PostAsJsonAsync(Route, Body([first], null, Line(raftId))), HttpStatusCode.Created);
        Assert.Equal(first, Assert.Single(plan.GetProperty("orders").EnumerateArray()).Id());

        // With no lot yet the order may still be changed, for another single one only.
        var line = Line(raftId, plan.GetProperty("lines")[0].Id());
        await RefusedAsync(await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body([first, second], plan.Text("rowVersion"), line)), "MSG-PLAN-07");
        var changed = await PlanAsync(await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body([second], plan.Text("rowVersion"), line)), HttpStatusCode.OK);
        Assert.Equal(second, Assert.Single(changed.GetProperty("orders").EnumerateArray()).Id());
    }

    [SqlServerFact]
    public async Task A_plan_with_a_lot_takes_no_other_order_but_its_open_lines_still_change()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var zoneId = (await owner.CreateZoneAsync()).Id();
        var (harvested, open) = (await RaftWithCycleAsync(owner, zoneId), await RaftWithCycleAsync(owner, zoneId));
        var (first, second) = (await OrderAsync(host), await OrderAsync(host));
        var plan = await PlanAsync(await owner.PostAsJsonAsync(Route, Body([first], null, Line(harvested), Line(open))), HttpStatusCode.Created);
        var lines = plan.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("raftId").GetGuid(), l => l.Id());

        // The lot of the first line, written straight to the tables: recording one has its own tests.
        await host.UseDbAsync(db =>
        {
            db.HarvestPlans.Single(p => p.Id == plan.Id()).StatusId = StatusIds.HarvestPlan.Harvesting;
            db.HarvestLots.Add(new HarvestLot
            {
                LotCode = $"TH-{NewCode()}", RaftId = harvested, CycleId = db.CultivationCycles.Single(c => c.RaftId == harvested).Id, HarvestedAt = DateTimeOffset.UtcNow.AddHours(-1), HarvestDate = Today,
                CageCount = 2m, KgPerCage = 40m, EstimatedKg = 80m, RecordedByAccountId = host.Owner.Account.Id, HarvestPlanLineId = lines[harvested],
            });
        });
        var rowVersion = (await owner.GetFromJsonAsync<JsonElement>($"{Route}/{plan.Id()}")).Text("rowVersion");
        object[] both = [Line(harvested, lines[harvested]), Line(open, lines[open])];

        var refused = await RefusedAsync(await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body([second], rowVersion, both)), "MSG-GEN-09");
        Assert.Equal("PLAN_ORDER_LOCKED", refused.Text("reasonCode"));

        var kept = await PlanAsync(
            await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body([first], rowVersion, Line(harvested, lines[harvested]), new { id = lines[open], raftId = open, expectedCageCount = 5 })), HttpStatusCode.OK);
        Assert.Equal(first, Assert.Single(kept.GetProperty("orders").EnumerateArray()).Id());
    }
}
