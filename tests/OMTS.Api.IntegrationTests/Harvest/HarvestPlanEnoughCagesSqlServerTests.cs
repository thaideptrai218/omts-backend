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

/// <summary>"Đã đủ lồng" and the person in charge of a harvest plan (decisions of 02/12/2026), on SQL Server.</summary>
public class HarvestPlanEnoughCagesSqlServerTests
{
    private const string Route = "/api/harvest-plans";
    private const int OrderedCages = 10;

    private sealed record Setup(Guid OrderId, Guid ZoneA, Guid ZoneB, Guid RaftA, Guid RaftB, Actor ManagerA, Actor ManagerB);

    private static async Task<Guid> RaftAsync(HttpClient owner, Guid zoneId)
    {
        var raftId = (await owner.CreateRaftAsync(zoneId)).Id();
        await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)));
        return raftId;
    }

    /// <summary>Two zones with a raft and a Zone Manager each, and an order of 10 cages made from a trader's request, written straight to the tables.</summary>
    private static async Task<Setup> SetupAsync(FarmingSqlServerHost host)
    {
        var owner = host.Owner.Client;
        var (zoneA, zoneB) = ((await owner.CreateZoneAsync()).Id(), (await owner.CreateZoneAsync()).Id());
        var (raftA, raftB) = (await RaftAsync(owner, zoneA), await RaftAsync(owner, zoneB));
        var (managerA, managerB) = (await host.StaffInZoneAsync(zoneA), await host.StaffInZoneAsync(zoneB));
        var customer = new Customer { Code = $"KH-{NewCode()}", Name = "Thương lái An", CooperativeId = host.CooperativeId };
        var order = new SalesOrder
        {
            Code = $"DH-{NewCode()}", OrderedAt = DateTimeOffset.UtcNow, OrderDate = Today, ReceivedByAccountId = host.Owner.Account.Id, CreatedByAccountId = host.Owner.Account.Id, Customer = customer,
            PurchaseRequest = new PurchaseRequest
            {
                Code = $"YC-{NewCode()}", Customer = customer, Product = new Product { Code = $"SP-{NewCode()}", Name = $"Hàu {NewCode()}" }, RequestedCages = OrderedCages,
                PickupDate = Today, SentAt = DateTimeOffset.UtcNow, StatusId = StatusIds.PurchaseRequest.AwaitingResponse,
            },
        };
        await host.UseDbAsync(db => db.SalesOrders.Add(order));
        return new Setup(order.Id, zoneA, zoneB, raftA, raftB, managerA, managerB);
    }

    private static Dictionary<string, object?> Body(Setup s, Guid? responsible, string? rowVersion = null, Guid? lineA = null, Guid? lineB = null) => new()
    {
        ["plannedAt"] = DateTimeOffset.UtcNow.AddDays(1), ["salesOrderIds"] = new[] { s.OrderId }, ["responsibleAccountId"] = responsible, ["rowVersion"] = rowVersion,
        ["lines"] = new object[] { new { id = lineA, raftId = s.RaftA, expectedCageCount = 6 }, new { id = lineB, raftId = s.RaftB, expectedCageCount = 4 } },
    };

    private static async Task<JsonElement> PlanAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal((expected, string.Empty), (response.StatusCode, response.StatusCode == expected ? string.Empty : await response.Content.ReadAsStringAsync()));
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("plan");
    }

    private static Task<JsonElement> ReadAsync(HttpClient client, Guid planId) => client.GetFromJsonAsync<JsonElement>($"{Route}/{planId}");

    private static Guid LineOf(JsonElement plan, Guid raftId) => plan.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("raftId").GetGuid() == raftId).Id();

    private static bool Offers(JsonElement plan) => plan.GetProperty("allowedActions").EnumerateArray().Any(a => a.GetString() == "EnoughCages");

    private static async Task<string?> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).Text("reasonCode");
    }

    /// <summary>The plan is confirmed and being harvested, with a lot of these cages on raft A, written straight to the tables: confirming and recording have their own tests.</summary>
    private static Task HarvestAsync(FarmingSqlServerHost host, Setup s, JsonElement plan, decimal cages) => host.UseDbAsync(db =>
    {
        var stored = db.HarvestPlans.Single(p => p.Id == plan.Id());
        (stored.StatusId, stored.AssignedAt, stored.AssignedByAccountId) = (StatusIds.HarvestPlan.Harvesting, DateTimeOffset.UtcNow, host.Owner.Account.Id);
        var line = LineOf(plan, s.RaftA);
        if (db.HarvestLots.SingleOrDefault(l => l.HarvestPlanLineId == line) is { } lot)
        {
            lot.CageCount = cages;
            return;
        }

        db.HarvestLots.Add(new HarvestLot
        {
            LotCode = $"TH-{NewCode()}", RaftId = s.RaftA, CycleId = db.CultivationCycles.Single(c => c.RaftId == s.RaftA).Id, HarvestedAt = DateTimeOffset.UtcNow.AddHours(-1), HarvestDate = Today,
            CageCount = cages, KgPerCage = 40m, EstimatedKg = cages * 40m, RecordedByAccountId = host.Owner.Account.Id, HarvestPlanLineId = line,
        });
    });

    [SqlServerFact]
    public async Task The_manager_in_charge_closes_the_rafts_of_every_zone_once_the_cages_of_the_order_are_recorded()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var s = await SetupAsync(host);
        var owner = host.Owner.Client;
        var plan = await PlanAsync(await owner.PostAsJsonAsync(Route, Body(s, s.ManagerA.Account.Id)), HttpStatusCode.Created);
        Assert.Equal((s.ManagerA.Account.Id, (decimal)OrderedCages, 0m), (plan.GetProperty("responsible").Id(), plan.GetProperty("orderedCages").GetDecimal(), plan.GetProperty("harvestedCages").GetDecimal()));

        // The person in charge of the plan is in charge of the raft of their zone; the other raft has the Zone Manager of its own.
        var works = plan.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("raftId").GetGuid(), l => l.GetProperty("workPlan"));
        Assert.Equal(s.ManagerA.Account.Id, works[s.RaftA].GetProperty("responsible").Id());

        await HarvestAsync(host, s, plan, 9m);
        Assert.False(Offers(await ReadAsync(s.ManagerA.Client, plan.Id())));
        Assert.Equal("NOT_ENOUGH_CAGES", await RefusedAsync(await s.ManagerA.Client.PostAsJsonAsync($"{Route}/{plan.Id()}/enough-cages", new { }), HttpStatusCode.Conflict));

        await HarvestAsync(host, s, plan, 10m);
        var ready = await ReadAsync(s.ManagerA.Client, plan.Id());
        Assert.True(Offers(ready));
        foreach (var other in new[] { owner, s.ManagerB.Client })
        {
            Assert.False(Offers(await ReadAsync(other, plan.Id())));
            Assert.Equal("NOT_IN_CHARGE_OF_PLAN", await RefusedAsync(await other.PostAsJsonAsync($"{Route}/{plan.Id()}/enough-cages", new { }), HttpStatusCode.Forbidden));
        }

        await PlanAsync(await s.ManagerA.Client.PostAsJsonAsync($"{Route}/{plan.Id()}/enough-cages", new { rowVersion = ready.Text("rowVersion") }), HttpStatusCode.OK);
        var done = await ReadAsync(owner, plan.Id());
        Assert.Equal(StatusIds.HarvestPlan.Completed, done.GetProperty("statusId").GetInt32());
        var closed = done.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("raftId").GetGuid() == s.RaftB);
        Assert.Equal((true, "Skipped", false), (closed.GetProperty("closed").GetBoolean(), closed.Text("state"), closed.GetProperty("canHarvest").GetBoolean()));
        var states = await host.QueryAsync(db => db.WorkDayPlans.AsNoTracking().Where(w => w.HarvestPlanLine!.PlanId == plan.Id()).ToDictionaryAsync(w => w.RaftId!.Value, w => w.Status));
        Assert.Equal((WorkDayPlanStatus.Completed, WorkDayPlanStatus.Cancelled), (states[s.RaftA], states[s.RaftB]));
        Assert.Equal(HttpStatusCode.Conflict, (await s.ManagerA.Client.PostAsJsonAsync($"{Route}/{plan.Id()}/enough-cages", new { })).StatusCode);
    }

    [SqlServerFact]
    public async Task The_maker_is_in_charge_by_default_and_the_owner_hands_an_open_plan_to_someone_who_may_be()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var s = await SetupAsync(host);
        var owner = host.Owner.Client;
        var stranger = await host.StaffInZoneAsync((await owner.CreateZoneAsync()).Id());
        var plan = await PlanAsync(await owner.PostAsJsonAsync(Route, Body(s, responsible: null)), HttpStatusCode.Created);
        Assert.Equal(host.Owner.Account.Id, plan.GetProperty("responsible").Id());

        var (a, b) = (LineOf(plan, s.RaftA), LineOf(plan, s.RaftB));
        var refused = await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body(s, stranger.Account.Id, plan.Text("rowVersion"), a, b));
        Assert.Equal((HttpStatusCode.BadRequest, "Responsible"), (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).Text("field")));

        var handed = await PlanAsync(await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body(s, s.ManagerB.Account.Id, plan.Text("rowVersion"), a, b)), HttpStatusCode.OK);
        Assert.Equal(s.ManagerB.Account.Id, handed.GetProperty("responsible").Id());
        // A client that does not know the field keeps the person.
        var kept = await PlanAsync(await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", Body(s, responsible: null, handed.Text("rowVersion"), a, b)), HttpStatusCode.OK);
        Assert.Equal(s.ManagerB.Account.Id, kept.GetProperty("responsible").Id());
    }

    [SqlServerFact]
    public async Task Removing_the_lot_opens_the_plan_again_and_the_closed_raft_can_be_taken_out_of_it()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var s = await SetupAsync(host);
        var owner = host.Owner.Client;
        var plan = await PlanAsync(await owner.PostAsJsonAsync(Route, Body(s, responsible: null)), HttpStatusCode.Created);
        await HarvestAsync(host, s, plan, 10m);
        await PlanAsync(await owner.PostAsJsonAsync($"{Route}/{plan.Id()}/enough-cages", new { }), HttpStatusCode.OK);

        var lot = await host.QueryAsync(db => db.HarvestLots.AsNoTracking().SingleAsync(l => l.HarvestPlanLine!.PlanId == plan.Id()));
        var view = await owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/{lot.Id}");
        var removed = await owner.PostAsJsonAsync($"/api/harvest-lots/{lot.Id}/remove", new { reason = "Đếm nhầm", rowVersion = view.Text("rowVersion") });
        Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());

        var open = await ReadAsync(owner, plan.Id());
        Assert.Equal((StatusIds.HarvestPlan.Harvesting, 0m, false), (open.GetProperty("statusId").GetInt32(), open.GetProperty("harvestedCages").GetDecimal(), Offers(open)));
        var body = Body(s, null, open.Text("rowVersion"), LineOf(open, s.RaftA), LineOf(open, s.RaftB));
        body["lines"] = new object[] { new { id = LineOf(open, s.RaftA), raftId = s.RaftA, expectedCageCount = 10 } };
        Assert.Single((await PlanAsync(await owner.PutAsJsonAsync($"{Route}/{plan.Id()}", body), HttpStatusCode.OK)).GetProperty("lines").EnumerateArray());
    }
}
