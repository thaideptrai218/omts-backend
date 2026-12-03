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
using static OMTS.Api.IntegrationTests.Harvest.HarvestPlanTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>Another order joins a running harvest trip: the trips offered, the extra cages, the notice to the person in charge, and what is refused, on SQL Server (owner request of 03/12/2026).</summary>
public class HarvestPlanJoinSqlServerTests
{
    private sealed record Trip(FarmingSqlServerHost Host, HttpClient Owner, Actor Manager, JsonElement Plan, Guid[] Rafts);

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

    /// <summary>A confirmed plan for a first order, with one line of 10 cages on each of the rafts and a Zone Manager in charge of them.</summary>
    private static async Task<Trip> ConfirmedTripAsync(FarmingSqlServerHost host, int rafts)
    {
        var owner = host.Owner.Client;
        var zoneId = (await owner.CreateZoneAsync()).Id();
        var manager = await host.StaffInZoneAsync(zoneId);
        var raftIds = new Guid[rafts];
        for (var i = 0; i < rafts; i++)
        {
            raftIds[i] = (await owner.CreateRaftAsync(zoneId)).Id();
            await owner.StartCycleAsync(raftIds[i], new CycleBody(Today.AddDays(-10)));
        }

        var body = PlanBody([.. raftIds.Select(r => PlanLine(r, [], cages: 10))]).WithPlanField("salesOrderIds", new[] { await OrderAsync(host) });
        var draft = await owner.CreatePlanAsync(body);
        var plan = await owner.PlanCommandAsync(draft.Id(), "assign");
        return new Trip(host, owner, manager, plan, raftIds);
    }

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, Guid planId, Guid orderId, string rowVersion, Guid lineId, decimal extra) =>
        client.PostAsJsonAsync($"{PlanRoute}/{planId}/orders", new { salesOrderId = orderId, rowVersion, lines = new[] { new { lineId, extraCages = extra } } });

    private static async Task<List<JsonElement>> OffersAsync(HttpClient owner, Guid orderId, Guid planId) =>
        (await owner.GetFromJsonAsync<JsonElement>($"{PlanRoute}/order-draft/{orderId}")).GetProperty("openPlans").EnumerateArray().Where(p => p.Id() == planId).ToList();

    private static Guid LineOf(JsonElement plan, Guid raftId) => plan.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("raftId").GetGuid() == raftId).Id();

    private static int CagesOf(JsonElement plan, Guid raftId) =>
        (int)plan.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("raftId").GetGuid() == raftId).GetProperty("expectedCageCount").GetDecimal();

    /// <summary>Who was told of more work on a line of the plan, and in what words.</summary>
    private static Task<List<(Guid Recipient, string Body)>> NoticesAsync(FarmingSqlServerHost host) => host.QueryAsync(async db => (await db.Notifications.AsNoTracking()
            .Where(n => n.Type == "WORK_DAY_PLAN_STAFFING" && n.Title == "Chuyến thu hoạch có thêm hàng" && n.Channel == NotificationChannel.InApp)
            .Select(n => new { Recipient = n.RecipientAccountId!.Value, n.Body }).ToListAsync())
        .Select(n => (n.Recipient, n.Body!)).ToList());

    private static async Task<List<Guid>> ToldAsync(FarmingSqlServerHost host) => [.. (await NoticesAsync(host)).Select(n => n.Recipient)];

    [SqlServerFact]
    public async Task A_running_plan_is_offered_to_another_order_which_adds_cages_and_the_person_in_charge_is_told()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var trip = await ConfirmedTripAsync(host, 2);
        var orderB = await OrderAsync(host);

        var offer = Assert.Single(await OffersAsync(trip.Owner, orderB, trip.Plan.Id()));
        Assert.Equal(2, offer.GetProperty("lines").GetArrayLength());
        var line = LineOf(trip.Plan, trip.Rafts[0]);
        var response = await JoinAsync(trip.Owner, trip.Plan.Id(), orderB, offer.Text("rowVersion"), line, 3);
        var joined = (await response.ReadAsync(HttpStatusCode.OK)).GetProperty("plan");

        Assert.Equal(2, joined.GetProperty("orders").GetArrayLength());
        Assert.Equal((13, 10), (CagesOf(joined, trip.Rafts[0]), CagesOf(joined, trip.Rafts[1])));
        var notice = Assert.Single(await NoticesAsync(host));
        Assert.Equal(trip.Manager.Account.Id, notice.Recipient);
        Assert.Contains("thu thêm 3 lồng (dự kiến 13 lồng)", notice.Body);
        Assert.Empty(await OffersAsync(trip.Owner, orderB, trip.Plan.Id()));
        await (await JoinAsync(trip.Owner, trip.Plan.Id(), orderB, joined.Text("rowVersion"), line, 1)).PlanProblemAsync(HttpStatusCode.Conflict, "MSG-PLAN-08");

        var late = await JoinAsync(trip.Owner, trip.Plan.Id(), await OrderAsync(host), offer.Text("rowVersion"), line, 1);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
    }

    [SqlServerFact]
    public async Task A_line_with_its_lot_takes_no_more_cages_and_a_half_cage_or_a_manager_is_refused()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var trip = await ConfirmedTripAsync(host, 2);
        var (recorded, open) = (LineOf(trip.Plan, trip.Rafts[0]), LineOf(trip.Plan, trip.Rafts[1]));
        var lot = new HarvestLot
        {
            LotCode = $"TH-{NewCode()}", RaftId = trip.Rafts[0], HarvestedAt = DateTimeOffset.UtcNow.AddHours(-1), HarvestDate = Today,
            CageCount = 10m, KgPerCage = 40m, EstimatedKg = 400m, RecordedByAccountId = host.Owner.Account.Id, HarvestPlanLineId = recorded,
        };
        await host.UseDbAsync(db =>
        {
            db.HarvestPlans.Single(p => p.Id == trip.Plan.Id()).StatusId = StatusIds.HarvestPlan.Harvesting;
            lot.CycleId = db.CultivationCycles.Single(c => c.RaftId == trip.Rafts[0]).Id;
            db.HarvestLots.Add(lot);
        });
        var orderB = await OrderAsync(host);
        var offer = Assert.Single(await OffersAsync(trip.Owner, orderB, trip.Plan.Id()));
        Assert.Equal(open, Assert.Single(offer.GetProperty("lines").EnumerateArray()).GetProperty("lineId").GetGuid());
        var version = offer.Text("rowVersion");

        Assert.Equal(HttpStatusCode.Forbidden, (await JoinAsync(trip.Manager.Client, trip.Plan.Id(), orderB, version, open, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await JoinAsync(trip.Owner, trip.Plan.Id(), orderB, version, open, 0.5m)).StatusCode);
        await (await JoinAsync(trip.Owner, trip.Plan.Id(), orderB, version, recorded, 1)).PlanProblemAsync(HttpStatusCode.Conflict, "MSG-PLAN-03");
        Assert.Empty(await ToldAsync(host));

        var response = await JoinAsync(trip.Owner, trip.Plan.Id(), orderB, version, open, 2);
        var joined = (await response.ReadAsync(HttpStatusCode.OK)).GetProperty("plan");
        Assert.Equal((10, 12), (CagesOf(joined, trip.Rafts[0]), CagesOf(joined, trip.Rafts[1])));
    }

    [SqlServerFact]
    public async Task Raising_the_cages_by_editing_the_plan_tells_the_person_in_charge_and_a_note_alone_does_not()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var trip = await ConfirmedTripAsync(host, 1);

        async Task SaveAsync(int cages, string note)
        {
            var current = await trip.Owner.GetPlanAsync(trip.Plan.Id());
            var body = PlanBody(PlanLine(trip.Rafts[0], [], LineOf(current, trip.Rafts[0]), cages))
                .WithPlanField("plannedAt", current.Text("plannedAt"))
                .WithPlanField("note", note)
                .WithPlanField("rowVersion", current.Text("rowVersion"))
                .WithPlanField("salesOrderIds", current.GetProperty("orders").EnumerateArray().Select(o => o.Id()).ToArray());
            await (await trip.Owner.PutAsJsonAsync($"{PlanRoute}/{trip.Plan.Id()}", body)).ReadAsync(HttpStatusCode.OK);
        }

        await SaveAsync(10, "Đi sớm");
        Assert.Empty(await ToldAsync(host));
        await SaveAsync(12, "Đi sớm");
        Assert.Equal([trip.Manager.Account.Id], await ToldAsync(host));
    }
}
