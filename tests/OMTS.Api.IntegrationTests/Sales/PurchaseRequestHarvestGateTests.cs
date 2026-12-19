using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;
using static OMTS.Api.IntegrationTests.Sales.PurchaseRequestTestKit;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>
/// Owner decision of 29/11/2026: the harvest of a purchase request is planned before it is accepted (a harvest plan serving its order, whose lines each have their work day
/// plan of kind Harvest), and the Owner accepts only once every one of those work day plans has enough people.
/// </summary>
public class PurchaseRequestHarvestGateTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    [Fact]
    public async Task The_owner_plans_the_harvest_of_a_request_as_a_work_day_plan_and_accepts_once_it_has_its_people()
    {
        var (owner, _, trader, productId) = await WorldAsync();
        var request = await trader.Client.PlaceAsync(productId, 10);
        var raft = await RaftAsync();

        Assert.Equal(["Work plan"], await (await AcceptAsIsAsync(owner, request.Id())).InvalidFieldsAsync());
        var plan = await (await PlanHarvestOfAsync(owner, request.Id(), raft.Id)).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(("Harvest", "Staffing", 2), (plan.Text("kind"), plan.Text("status"), plan.GetProperty("requiredPeople").GetInt32()));
        var purchase = plan.GetProperty("purchaseRequest");
        Assert.Equal((request.Id(), 10), (purchase.GetProperty("id").GetGuid(), purchase.GetProperty("cages").GetInt32()));
        // One plan per request, and the request is not accepted while the plan is short of people.
        Assert.Equal(HttpStatusCode.Conflict, (await PlanHarvestOfAsync(owner, request.Id(), raft.Id)).StatusCode);
        Assert.Equal(["Work plan"], await (await AcceptAsIsAsync(owner, request.Id())).InvalidFieldsAsync());

        await factory.UseDbAsync(async db => (await db.Set<WorkDayPlan>().SingleAsync(p => p.Id == plan.Id())).Status = WorkDayPlanStatus.Ready);
        (await AcceptAsIsAsync(owner, request.Id())).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Only_the_owner_plans_the_harvest_of_a_request_that_waits_for_its_answer_and_a_decline_cancels_the_plan()
    {
        var (owner, _, trader, productId) = await WorldAsync();
        var raft = await RaftAsync();
        var manager = await factory.ZoneManagerAsync(await factory.AddZoneAsync(NewCode()));
        var request = await trader.Client.PlaceAsync(productId, 10);

        Assert.Equal(HttpStatusCode.Forbidden, (await PlanHarvestOfAsync(manager, request.Id(), raft.Id)).StatusCode);
        Assert.Equal(["Work date"], await (await PlanHarvestOfAsync(owner, request.Id(), raft.Id, Today.AddDays(5))).InvalidFieldsAsync());
        Assert.Equal(["Purchase request"], await (await PlanHarvestOfAsync(owner, Guid.NewGuid(), raft.Id)).InvalidFieldsAsync());
        // A harvest plan without a request still comes from a line of a harvest plan.
        Assert.Equal(HttpStatusCode.Conflict, (await PlanHarvestOfAsync(owner, null, raft.Id)).StatusCode);

        // Owner decisions of 29/11/2026: the harvest is also planned while the trader has not answered a proposal, on a day not after the date proposed.
        var proposed = await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/propose",
            new { cages = 8, pricePerKg = 45_000m, pickupDate = Today.AddDays(1), rowVersion = (await owner.ViewedByStaffAsync(request.Id())).RowVersion() });
        proposed.EnsureSuccessStatusCode();
        Assert.Equal(["Work date"], await (await PlanHarvestOfAsync(owner, request.Id(), raft.Id, Today.AddDays(2))).InvalidFieldsAsync());
        (await PlanHarvestOfAsync(owner, request.Id(), raft.Id, Today.AddDays(1))).EnsureSuccessStatusCode();
        (await owner.DeclineAsync(await owner.ViewedByStaffAsync(request.Id()))).EnsureSuccessStatusCode();
        Assert.Equal(["Purchase request"], await (await PlanHarvestOfAsync(owner, request.Id(), raft.Id)).InvalidFieldsAsync());

        var other = await trader.Client.PlaceAsync(productId, 10);
        var plan = await (await PlanHarvestOfAsync(owner, other.Id(), raft.Id)).ReadAsync(HttpStatusCode.OK);
        (await owner.DeclineAsync(await owner.ViewedByStaffAsync(other.Id()))).EnsureSuccessStatusCode();
        var cancelled = await owner.GetFromJsonAsync<JsonElement>($"/api/work-day-plans/{plan.Id()}");
        Assert.Equal("Cancelled", cancelled.Text("status"));
    }

    [Fact]
    public async Task A_request_is_accepted_only_once_the_work_day_plans_of_its_harvest_have_enough_people()
    {
        var (owner, ownerId, trader, productId) = await WorldAsync();
        var request = await trader.Client.PlaceAsync(productId, 10);

        Assert.Equal(["Work plan"], await (await AcceptAsIsAsync(owner, request.Id())).InvalidFieldsAsync());

        var orderId = (await owner.ViewedByStaffAsync(request.Id())).GetProperty("salesOrderId").GetGuid();
        var (_, workPlanId) = await HarvestPlanAsync(orderId, ownerId, WorkDayPlanStatus.Staffing);
        Assert.Equal(["Work plan"], await (await AcceptAsIsAsync(owner, request.Id())).InvalidFieldsAsync());

        await factory.UseDbAsync(async db => (await db.Set<WorkDayPlan>().SingleAsync(p => p.Id == workPlanId)).Status = WorkDayPlanStatus.Ready);
        var accepted = await (await AcceptAsIsAsync(owner, request.Id())).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(StatusIds.PurchaseRequest.Accepted, accepted.GetProperty("statusId").GetInt32());
    }

    [Fact]
    public async Task A_cancelled_harvest_plan_counts_for_nothing_and_every_line_must_have_its_people()
    {
        var (owner, ownerId, trader, productId) = await WorldAsync();
        var request = await trader.Client.PlaceAsync(productId, 10);
        var orderId = (await owner.ViewedByStaffAsync(request.Id())).GetProperty("salesOrderId").GetGuid();

        var (cancelled, _) = await HarvestPlanAsync(orderId, ownerId, WorkDayPlanStatus.Ready);
        await factory.UseDbAsync(async db => (await db.Set<HarvestPlan>().SingleAsync(p => p.Id == cancelled)).StatusId = StatusIds.HarvestPlan.Cancelled);
        Assert.Equal(["Work plan"], await (await AcceptAsIsAsync(owner, request.Id())).InvalidFieldsAsync());

        await HarvestPlanAsync(orderId, ownerId, WorkDayPlanStatus.Ready);
        await HarvestPlanAsync(orderId, ownerId, WorkDayPlanStatus.Staffing);
        Assert.Equal(["Work plan"], await (await AcceptAsIsAsync(owner, request.Id())).InvalidFieldsAsync());
    }

    // Owner decisions of 29/11/2026: a plan short of people, or anything else, is sent to the trader as other terms, also once the harvest is planned.
    [Fact]
    public async Task The_owner_proposes_other_terms_also_once_the_harvest_is_planned()
    {
        var (owner, ownerId, trader, productId) = await WorldAsync();
        var request = await trader.Client.PlaceAsync(productId, 10);
        var view = await owner.ViewedByStaffAsync(request.Id());
        await HarvestPlanAsync(view.GetProperty("salesOrderId").GetGuid(), ownerId, WorkDayPlanStatus.Staffing);

        var proposal = await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/propose", new { cages = 8, pricePerKg = 45_000m, rowVersion = view.RowVersion() });

        Assert.Equal(StatusIds.PurchaseRequest.AwaitingTraderAgreement, (await proposal.ReadAsync(HttpStatusCode.OK)).GetProperty("statusId").GetInt32());
    }

    // The dates of the terms never fall before the work day of the harvest planned: proposed, sent back or accepted.
    [Fact]
    public async Task The_terms_keep_to_the_work_day_of_the_harvest_planned_and_the_trader_sends_other_terms_back()
    {
        var (owner, _, trader, productId) = await WorldAsync();
        var raft = await RaftAsync();
        var request = await trader.Client.PlaceAsync(productId, 10, Today.AddDays(3));
        (await PlanHarvestOfAsync(owner, request.Id(), raft.Id, Today.AddDays(2))).EnsureSuccessStatusCode();

        var tooEarly = await ProposeAsync(owner, request.Id(), 8, 45_000m, Today.AddDays(1));
        Assert.Equal(["Proposed pickup date"], await tooEarly.InvalidFieldsAsync());
        (await ProposeAsync(owner, request.Id(), 8, 45_000m, null)).EnsureSuccessStatusCode();

        var mine = await trader.Client.MineAsync(request.Id());
        Assert.Equal(Today.AddDays(2), DateOnly.Parse(mine.Text("earliestPickupDate")!));
        Assert.Equal(Today.AddDays(3), DateOnly.Parse(mine.GetProperty("proposal").Text("pickupDate")!));
        Assert.Equal(HttpStatusCode.BadRequest, (await CounterAsync(trader.Client, mine, 8, 45_000m, Today.AddDays(3))).StatusCode);
        Assert.Equal(["Pickup date"], await (await CounterAsync(trader.Client, mine, 9, 45_000m, Today.AddDays(1))).InvalidFieldsAsync());
        (await CounterAsync(trader.Client, mine, 9, 47_000m, Today.AddDays(4), "Lấy 9 lồng")).EnsureSuccessStatusCode();

        var staff = await owner.ViewedByStaffAsync(request.Id());
        Assert.Equal((StatusIds.PurchaseRequest.AwaitingResponse, 9, 47_000m), (staff.GetProperty("statusId").GetInt32(), staff.GetProperty("agreedCages").GetInt32(), staff.GetProperty("agreedPricePerKg").GetDecimal()));
        Assert.Equal(["Pickup date"], await (await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/accept",
            new { acceptedCages = 9, pickupDate = Today.AddDays(1), payLaterAgreed = false, rowVersion = staff.RowVersion() })).InvalidFieldsAsync());
    }

    private static async Task<HttpResponseMessage> ProposeAsync(HttpClient owner, Guid requestId, int cages, decimal pricePerKg, DateOnly? pickupDate) =>
        await owner.PostAsJsonAsync($"/api/purchase-requests/{requestId}/propose",
            new { cages, pricePerKg, pickupDate, rowVersion = (await owner.ViewedByStaffAsync(requestId)).RowVersion() });

    private static Task<HttpResponseMessage> CounterAsync(HttpClient trader, JsonElement mine, int cages, decimal pricePerKg, DateOnly pickupDate, string? note = null) =>
        trader.PostAsJsonAsync($"/api/me/purchase-requests/{mine.Id()}/counter", new { cages, pricePerKg, pickupDate, note, rowVersion = mine.RowVersion() });

    private async Task<(HttpClient Owner, Guid OwnerId, TraderActor Trader, Guid ProductId)> WorldAsync()
    {
        var owner = await factory.PurchasingOwnerAsync();
        var ownerId = (await (await owner.GetAsync("/api/me")).ReadAsync(HttpStatusCode.OK)).GetProperty("accountId").GetGuid();
        var product = await (await owner.PostAsJsonAsync("/api/products", new
        {
            name = $"Hàu {NewCode()}",
            unitPrice = 60_000,
            units = new object[] { new { unitName = "Lồng", factor = 25, salePrice = 1_500_000m } },
        })).ReadAsync(HttpStatusCode.Created);
        return (owner, ownerId, await factory.TraderAsync(), product.GetProperty("product").Id());
    }

    // The accept the Owner sends from the screen, without the staffing a test kit accept puts in place first.
    private static async Task<HttpResponseMessage> AcceptAsIsAsync(HttpClient owner, Guid requestId)
    {
        var view = await owner.ViewedByStaffAsync(requestId);
        return await owner.PostAsJsonAsync($"/api/purchase-requests/{requestId}/accept",
            new { acceptedCages = 10, pickupDate = Today.AddDays(2), payLaterAgreed = false, rowVersion = view.RowVersion() });
    }

    private async Task<Raft> RaftAsync()
    {
        var raft = new Raft { ZoneId = (await factory.AddZoneAsync(NewCode())).Id, Code = NewCode() };
        await factory.UseDbAsync(db => db.Rafts.Add(raft));
        return raft;
    }

    private static DateTimeOffset At(DateOnly day, int hour) => new(day.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.FromHours(7));

    private static Task<HttpResponseMessage> PlanHarvestOfAsync(HttpClient client, Guid? requestId, Guid raftId, DateOnly? workDate = null) =>
        client.PostAsJsonAsync("/api/work-day-plans", new
        {
            kind = "Harvest", workDate = workDate ?? Today.AddDays(1), raftId, requiredPeople = 2, purchaseRequestId = requestId, clientOperationId = Guid.NewGuid(),
            startsAt = At(workDate ?? Today.AddDays(1), 7), expectedEndAt = At(workDate ?? Today.AddDays(1), 13),
        });

    // A harvest plan serving the order, with one line whose work day plan has the given status.
    private async Task<(Guid PlanId, Guid WorkPlanId)> HarvestPlanAsync(Guid orderId, Guid ownerId, WorkDayPlanStatus status)
    {
        var zone = await factory.AddZoneAsync(NewCode());
        var raft = new Raft { ZoneId = zone.Id, Code = NewCode() };
        var harvest = new HarvestPlan { Code = "KHT" + NewCode()[..8], PlannedAt = DateTimeOffset.UtcNow, PlannedDate = Today.AddDays(1), CreatedByAccountId = ownerId };
        var line = new HarvestPlanLine { Plan = harvest, LineNumber = 1, Raft = raft, ExpectedCageCount = 10 };
        var plan = new WorkDayPlan
        {
            Code = "KNL" + NewCode()[..8], Kind = WorkDayPlanKind.Harvest, Status = status, WorkDate = Today.AddDays(1), ZoneId = zone.Id, Raft = raft,
            HarvestPlanLine = line, CreatorAccountId = ownerId, ResponsibleAccountId = ownerId, RequiredPeople = 2, ClientOperationId = Guid.NewGuid(),
        };
        await factory.UseDbAsync(db => db.AddRange(raft, harvest, line, plan, new SalesOrderHarvestPlan { OrderId = orderId, Plan = harvest }));
        return (harvest.Id, plan.Id);
    }
}
