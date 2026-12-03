using System.Net.Http.Json;
using System.Text.Json;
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

/// <summary>The kg of a lot reserved for the order of its weighing sheet (decision of 03/12/2026), on SQL Server: the lots for sale list what is free after the reserve, and the sheets of the order.</summary>
public class HarvestLotReserveSqlServerTests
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
        // The one sheet of the lot, for the order of the plan when there is one, holds the weighing and the cages.
        var sheet = LotSheetFactory.Next(lot, null);
        (sheet.SalesOrderId, sheet.WeighedKg, sheet.WeighedAt, sheet.WeighedOn, sheet.WeighedByAccountId) = (orderId, 80m, lot.WeighedAt, Today, host.Owner.Account.Id);
        for (var number = 1; number <= 2; number++)
        {
            sheet.Cages.Add(new HarvestLotCage { LotId = lot.Id, SheetId = sheet.Id, Number = number, Kg = 40m, WeighedAt = DateTimeOffset.UtcNow, WeighedByAccountId = host.Owner.Account.Id });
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

    private static async Task<JsonElement> ForSaleAsync(HttpClient owner, Guid? orderId = null) =>
        await owner.GetFromJsonAsync<JsonElement>($"/api/harvest-lots/for-sale{(orderId is { } id ? $"?salesOrderId={id}" : "")}");

    private static JsonElement? Lot(JsonElement forSale, Guid lotId) =>
        forSale.GetProperty("lots").EnumerateArray().Where(l => l.Id() == lotId).Select(l => (JsonElement?)l).FirstOrDefault();

    [SqlServerFact]
    public async Task The_kg_of_a_sheet_are_held_for_its_open_order_and_free_once_the_order_is_over()
    {
        await using var host = await FarmingSqlServerHost.StartAsync();
        var owner = host.Owner.Client;
        var raftId = (await owner.CreateRaftAsync((await owner.CreateZoneAsync()).Id())).Id();
        var cycleId = (await owner.StartCycleAsync(raftId, new CycleBody(Today.AddDays(-10)))).Id();
        var (mine, other) = (await OrderAsync(host), await OrderAsync(host));
        var lotId = await LotAsync(host, raftId, cycleId, mine);
        var loose = await LotAsync(host, raftId, cycleId, orderId: null);

        var forMine = await ForSaleAsync(owner, mine);
        Assert.Equal(0m, Lot(forMine, lotId)!.Value.GetProperty("freeKg").GetDecimal());
        Assert.Equal(80m, Lot(forMine, loose)!.Value.GetProperty("freeKg").GetDecimal());
        Assert.Equal(lotId, Assert.Single(forMine.GetProperty("orderSheets").EnumerateArray()).GetProperty("lotId").GetGuid());
        // The lot held for another order is of no use to this one.
        var forOther = await ForSaleAsync(owner, other);
        Assert.Null(Lot(forOther, lotId));
        Assert.Empty(forOther.GetProperty("orderSheets").EnumerateArray());
        Assert.Equal(0m, Lot(await ForSaleAsync(owner), lotId)!.Value.GetProperty("freeKg").GetDecimal());

        foreach (var over in new[] { StatusIds.SalesOrder.Completed, StatusIds.SalesOrder.Cancelled })
        {
            await host.UseDbAsync(db => db.SalesOrders.Single(o => o.Id == mine).StatusId = over);
            Assert.Equal(80m, Lot(await ForSaleAsync(owner, other), lotId)!.Value.GetProperty("freeKg").GetDecimal());
        }
    }
}
