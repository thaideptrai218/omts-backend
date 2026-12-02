using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>Which lots an invoice may take (decisions of 02/12/2026), on SQL Server: the lot of an open order is held for it, and a cage corrected since the weighing holds the lot.</summary>
public class HarvestLotInvoiceGuardSqlServerTests
{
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

    /// <summary>A weighed lot for sale (2 cages, 80 kg) of a plan that serves the order, or of no plan, written straight to the tables.</summary>
    private static async Task<Guid> LotAsync(FarmingSqlServerHost host, Guid raftId, Guid cycleId, Guid? orderId)
    {
        var lot = new HarvestLot
        {
            LotCode = $"TH-{NewCode()}", RaftId = raftId, CycleId = cycleId, HarvestedAt = DateTimeOffset.UtcNow.AddHours(-2), HarvestDate = Today, CageCount = 2m, KgPerCage = 40m, EstimatedKg = 80m,
            RecordedByAccountId = host.Owner.Account.Id, StatusId = StatusIds.HarvestLot.Open, WeighedKg = 80m, WeighedAt = DateTimeOffset.UtcNow.AddHours(-1), WeighedOn = Today, WeighedByAccountId = host.Owner.Account.Id,
        };
        for (var number = 1; number <= 2; number++)
        {
            lot.Cages.Add(new HarvestLotCage { LotId = lot.Id, Number = number, Kg = 40m, WeighedAt = DateTimeOffset.UtcNow, WeighedByAccountId = host.Owner.Account.Id });
        }

        if (orderId is not { } order)
        {
            await host.UseDbAsync(db => db.HarvestLots.Add(lot));
            return lot.Id;
        }

        var plan = new HarvestPlan { Code = $"KHT-{NewCode()}", PlannedAt = DateTimeOffset.UtcNow, PlannedDate = Today, CreatedByAccountId = host.Owner.Account.Id, StatusId = StatusIds.HarvestPlan.Completed };
        plan.Lines.Add(new HarvestPlanLine { LineNumber = 1, RaftId = raftId, Lot = lot });
        plan.Orders.Add(new SalesOrderHarvestPlan { OrderId = order });
        await host.UseDbAsync(db => db.HarvestPlans.Add(plan));
        return lot.Id;
    }

    private static async Task<string?> ReasonAsync(FarmingSqlServerHost host, Guid lotId, Guid? orderId)
    {
        using var scope = host.Api.Services.CreateScope();
        var lots = await scope.ServiceProvider.GetRequiredService<IHarvestLotRepository>().ListForInvoiceAsync([lotId], default);
        var refused = await scope.ServiceProvider.GetRequiredService<HarvestLotInvoiceGuard>().EnsureInvoiceableAsync(lots, orderId, default);
        return (string?)refused?.Details?["reasonCode"];
    }

    private static async Task<IReadOnlySet<Guid>> ForSaleAsync(HttpClient owner, Guid? orderId = null) =>
        (await owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/for-sale{(orderId is { } id ? $"?salesOrderId={id}" : "")}")).GetProperty("lots").EnumerateArray().Select(l => l.Id()).ToHashSet();

    [SqlServerFact]
    public async Task A_lot_is_held_for_its_open_order_and_free_once_the_order_is_over()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var raftId = (await owner.CreateRaftAsync((await owner.CreateZoneAsync()).Id())).Id();
        var cycleId = (await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)))).Id();
        var (mine, other) = (await OrderAsync(host), await OrderAsync(host));
        var lotId = await LotAsync(host, raftId, cycleId, mine);
        var loose = await LotAsync(host, raftId, cycleId, orderId: null);

        Assert.Null(await ReasonAsync(host, lotId, mine));
        Assert.Equal("LOT_FOR_ANOTHER_ORDER", await ReasonAsync(host, lotId, other));
        Assert.Equal("LOT_FOR_ANOTHER_ORDER", await ReasonAsync(host, lotId, orderId: null));
        Assert.Null(await ReasonAsync(host, loose, other));
        Assert.Equal(new[] { lotId, loose }.Order(), (await ForSaleAsync(owner, mine)).Order());
        Assert.Equal(loose, Assert.Single(await ForSaleAsync(owner, other)));
        Assert.Equal(new[] { lotId, loose }.Order(), (await ForSaleAsync(owner)).Order());

        foreach (var over in new[] { StatusIds.SalesOrder.Completed, StatusIds.SalesOrder.Cancelled })
        {
            await host.UseDbAsync(db => db.SalesOrders.Single(o => o.Id == mine).StatusId = over);
            Assert.Null(await ReasonAsync(host, lotId, other));
            Assert.Equal(new[] { lotId, loose }.Order(), (await ForSaleAsync(owner, other)).Order());
        }
    }

    [SqlServerFact]
    public async Task A_corrected_cage_holds_the_lot_until_the_weighing_is_completed_again()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var raftId = (await owner.CreateRaftAsync((await owner.CreateZoneAsync()).Id())).Id();
        var cycleId = (await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)))).Id();
        var order = await OrderAsync(host);
        var lotId = await LotAsync(host, raftId, cycleId, orderId: null);
        Assert.Null(await ReasonAsync(host, lotId, order));

        var sheet = await owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/{lotId}/cages");
        (await owner.PutAsJsonAsync($"/api/harvest-lots/{lotId}/cages/{sheet.GetProperty("cages")[0].Id()}", new { kg = 38m })).EnsureSuccessStatusCode();
        Assert.Equal("WEIGHING_NOT_COMPLETED", await ReasonAsync(host, lotId, order));

        var corrected = await owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/{lotId}/cages");
        (await owner.PostAsJsonAsync($"/api/harvest-lots/{lotId}/weigh", new { rowVersion = corrected.Text("rowVersion") })).EnsureSuccessStatusCode();
        Assert.Null(await ReasonAsync(host, lotId, order));
    }
}
