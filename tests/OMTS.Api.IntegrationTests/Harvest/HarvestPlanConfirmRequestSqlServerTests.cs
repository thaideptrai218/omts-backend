using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Harvest.HarvestPlanTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>"Chốt kế hoạch" waits for the purchase requests behind the orders of the plan to be accepted, on SQL Server (owner decision of 08/12/2026).</summary>
public class HarvestPlanConfirmRequestSqlServerTests
{
    /// <summary>An open order written straight to the tables, with the waiting purchase request it was made from when <paramref name="requested"/>.</summary>
    private static async Task<SalesOrder> OrderAsync(FarmingSqlServerHost host, bool requested)
    {
        var customer = new Customer { Code = $"KH-{NewCode()}", Name = "Khách An", CooperativeId = host.CooperativeId };
        var product = new Product { Code = $"SP-{NewCode()}", Name = $"Hàu sữa {NewCode()}" };
        var order = new SalesOrder
        {
            Code = $"DH-{NewCode()}", OrderedAt = DateTimeOffset.UtcNow, OrderDate = Today, ReceivedByAccountId = host.Owner.Account.Id, CreatedByAccountId = host.Owner.Account.Id,
            Customer = customer,
            PurchaseRequest = requested
                ? new PurchaseRequest { Code = $"YC-{NewCode()}", Customer = customer, Product = product, ProductName = product.Name, RequestedCages = 10, PickupDate = Today.AddDays(1), SentAt = DateTimeOffset.UtcNow, ClientOperationId = Guid.NewGuid() }
                : null,
        };
        await host.UseDbAsync(db => db.SalesOrders.Add(order));
        return order;
    }

    [SqlServerFact]
    public async Task A_plan_is_confirmed_only_once_the_requests_of_its_orders_are_accepted()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var raftId = (await owner.CreateRaftAsync((await owner.CreateZoneAsync()).Id())).Id();
        await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)));
        var (asked, walkIn) = (await OrderAsync(host, requested: true), await OrderAsync(host, requested: false));
        var requestCode = asked.PurchaseRequest!.Code;
        var draft = await owner.CreatePlanAsync(PlanBody(PlanLine(raftId, [], cages: 10)).WithPlanField("salesOrderIds", new[] { asked.Id, walkIn.Id }));
        Assert.Equal([requestCode], draft.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("unacceptedRequestCode").GetString()).OfType<string>());

        // Refused before any crew is locked, even when the Owner would confirm short of people.
        var refused = await (await owner.PostAsJsonAsync($"{PlanRoute}/{draft.Id()}/confirm", new { confirmShort = true })).ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(("MSG-GEN-09", "REQUEST_NOT_ACCEPTED", requestCode), (refused.Text("code"), refused.Text("reasonCode"), refused.GetProperty("requestCodes")[0].GetString()));
        var kept = await owner.GetPlanAsync(draft.Id());
        Assert.Equal((StatusIds.HarvestPlan.Draft, draft.GetProperty("lines")[0].GetProperty("workPlan").Text("status")), (kept.StatusId(), kept.GetProperty("lines")[0].GetProperty("workPlan").Text("status")));

        // The way through: the crews get their people, the request is accepted, then the plan is confirmed.
        await owner.StaffPlansAsync(draft.Id());
        var waiting = await owner.GetFromJsonAsync<JsonElement>($"/api/purchase-requests/{asked.PurchaseRequestId}");
        await (await owner.PostAsJsonAsync($"/api/purchase-requests/{asked.PurchaseRequestId}/accept",
            new { acceptedCages = 10, pickupDate = Today.AddDays(1), payLaterAgreed = false, rowVersion = waiting.Text("rowVersion") })).ReadAsync(HttpStatusCode.OK);
        var confirmed = await owner.PlanCommandAsync(draft.Id(), "assign");
        Assert.Equal(StatusIds.HarvestPlan.Assigned, confirmed.StatusId());

        // An order that joins a confirmed plan is not held back: its request can only be accepted once a plan serves it. Its weighing still waits for the acceptance.
        var late = await OrderAsync(host, requested: true);
        var joined = await (await owner.PostAsJsonAsync($"{PlanRoute}/{draft.Id()}/orders",
            new { salesOrderId = late.Id, rowVersion = confirmed.Text("rowVersion"), lines = new[] { new { lineId = confirmed.LineId(), extraCages = 2 } } })).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(3, joined.GetProperty("plan").GetProperty("orders").GetArrayLength());
    }
}
