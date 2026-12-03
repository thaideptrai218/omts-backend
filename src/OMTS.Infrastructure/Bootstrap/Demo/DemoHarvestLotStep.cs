using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;

namespace OMTS.Infrastructure.Bootstrap.Demo;

/// <summary>
/// HARVEST-01: harvest lots on the first raft of each In Use demo zone and the second raft of the first, by the Zone Manager of the zone, dated today as a lot always is. Each first raft has
/// two trips on one day (lot codes without and with -2): one lane ends Being harvested and one Harvested. The second raft has every seeded lane finished, so its manager has the reminder to close
/// the cycle (MSG-CYCLE-08), and the Owner has the harvest notifications to review (MSG-HARVEST-01). Every lot is weighed at once (a little under its estimate), so it is for sale and its products have stock.
/// The third raft of each zone stays Growing, with sessions that can still be corrected. Matched by
/// the audit log, as a lot code holds the day it was first run: a rerun adds nothing and does not bring back a lot the user removed. A raft with too little seed on an older database is passed over.
/// </summary>
internal sealed class DemoHarvestLotStep : IDemoSeedStep
{
    private const int CagesOfATrip = 8;

    private static readonly (string ZoneCode, string Manager, int[] RaftNumbers)[] Zones =
    [
        (DemoFarmingZoneStep.ZoneOne, "quanlyvung1", [1, 2]),
        (DemoFarmingZoneStep.ZoneTwo, "quanlyvung2", [1]),
    ];

    public string Name => "harvest lots";

    public async Task<int> RunAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var created = 0;
        foreach (var (zoneCode, manager, raftNumbers) in Zones)
        {
            var zoneId = await context.Db.FarmingZones.Where(z => z.Code == zoneCode).Select(z => z.Id).SingleAsync(cancellationToken);
            var actor = await DemoCultivationLogStep.ActorAsync(context, PermissionFunctions.Harvests, manager, zoneId, cancellationToken);
            using var acting = context.Get<AmbientActor>().Use(actor);
            foreach (var number in raftNumbers)
            {
                created += await HarvestRaftAsync(context, zoneId, zoneCode, DemoRaftStep.RaftCode(zoneCode, number), number, cancellationToken);
            }
        }

        return created;
    }

    private static async Task<int> HarvestRaftAsync(
        DemoSeedContext context, Guid zoneId, string zoneCode, string raftCode, int number, CancellationToken cancellationToken)
    {
        var db = context.Db;
        var cycle = await db.CultivationCycles.AsNoTracking()
            .Where(c => c.Raft.ZoneId == zoneId && c.Raft.Code == raftCode && c.StatusId == StatusIds.CultivationCycle.Open
                && c.Raft.StatusId == StatusIds.Usage.InUse && c.Raft.Zone.StatusId == StatusIds.Usage.InUse)
            .Select(c => new { c.Id, c.RaftId, c.ProductId })
            .FirstOrDefaultAsync(cancellationToken);
        var codesOfRaft = $"{HarvestLotCodes.RaftPart(zoneCode, raftCode)}-";
        if (cycle is null
            || await db.AuditEvents.AnyAsync(e => e.Action == HarvestLotAudit.Created && e.ZoneId == zoneId && e.RecordCode != null && e.RecordCode.StartsWith(codesOfRaft), cancellationToken))
        {
            return 0;
        }

        var lanes = await db.SeedingRecordLanes.AsNoTracking()
            .Where(l => l.SeedingRecord.CycleId == cycle.Id && l.Lane.StatusId == StatusIds.Lane.InUse)
            .Select(l => l.Lane.LaneNumber).Distinct().OrderBy(n => n).ToListAsync(cancellationToken);
        if (lanes.Count < 2)
        {
            return 0;
        }

        // The lots of the first raft of the first zone carry their product line, so the product has stock; the others stay as lots recorded before products, which count in no stock.
        // A lot holds one product: the one the cycle farms.
        var products = await db.Products.AsNoTracking().Where(p => p.Name == "Hàu bản địa Vân Đồn" || p.Name == "Hàu Thái Bình Dương").ToDictionaryAsync(p => p.Name, p => p.Id, cancellationToken);
        var split = number == 1 && zoneCode == DemoFarmingZoneStep.ZoneOne && products.Count == 2 && (cycle.ProductId is null || products.ContainsValue(cycle.ProductId.Value));
        // A demo cycle has no product until the last step: the first lots give the cycle theirs (Hàu bản địa Vân Đồn).
        var main = cycle.ProductId ?? products.GetValueOrDefault("Hàu bản địa Vân Đồn");
        if (split && cycle.ProductId is null)
        {
            await db.CultivationCycles.Where(c => c.Id == cycle.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.ProductId, main), cancellationToken);
        }

        var trips = number == 1
            ? new[]
            {
                new RecordHarvestRequest(
                    lanes.Take(2).ToList(), [], CagesOfATrip, null,
                    ProductLines: split ? [new(main, CagesOfATrip, null)] : null),
                new RecordHarvestRequest(
                    [lanes[1]], [lanes[1]], CagesOfATrip / 2, 180m, ProductLines: split ? [new(main, CagesOfATrip / 2, 180m)] : null),
            }
            : [new RecordHarvestRequest(lanes, lanes, CagesOfATrip * lanes.Count, null)];
        var service = context.Get<HarvestLotRecordingService>();
        for (var trip = 0; trip < trips.Length; trip++)
        {
            var recorded = DemoSeedContext.Ensure(
                await service.RecordAsync(cycle.RaftId, trips[trip], [DemoFiles.HarvestLotPhoto(number * 10 + trip)], cancellationToken, allowWithoutPlan: true), $"harvest of raft {raftCode}");
            await WeighAsync(context, recorded.Lot, raftCode, cancellationToken);
        }

        return trips.Length;
    }

    /// <summary>
    /// The weighing of a recorded lot as the Cooperative Owner does it at the port (the weighing sheets are the Owner's only): cage by cage, 98 % of the estimate of each product line (or of the lot) shared over its cages, then completed, so the lot is
    /// for sale.
    /// </summary>
    private static async Task WeighAsync(DemoSeedContext context, HarvestLotView lot, string raftCode, CancellationToken cancellationToken)
    {
        using var asOwner = context.Get<AmbientActor>().Use(context.OwnerId);
        var cages = context.Get<HarvestLotCageService>();
        var shares = lot.ProductLines.Count == 0
            ? [((Guid?)null, lot.CageCount, lot.EstimatedKg)]
            : lot.ProductLines.Select(line => ((Guid?)line.ProductId, line.CageCount, line.Kg)).ToList();
        foreach (var (productId, cageCount, kg) in shares)
        {
            foreach (var cageKg in CageKgs(decimal.Round(kg * 0.98m, 3), cageCount))
            {
                DemoSeedContext.Ensure(await cages.AddAsync(lot.Id, null, new AddLotCageRequest(null, productId, cageKg), cancellationToken), $"a cage of the harvest of raft {raftCode}");
            }
        }

        // A lot recorded without a plan has its one sheet; its version is the one to complete.
        var sheet = DemoSeedContext.Ensure(await cages.SheetAsync(lot.Id, null, cancellationToken), $"weighing sheet of the harvest of raft {raftCode}");
        var request = new WeighHarvestLotRequest(sheet.RowVersion, null);
        DemoSeedContext.Ensure(await context.Get<HarvestLotWeighingService>().WeighAsync(lot.Id, null, request, cancellationToken), $"weighing of the harvest of raft {raftCode}");
    }

    /// <summary>The kg of each cage of a share: one cage per cage counted (half a cage is one more), the kg shared evenly and the last cage taking what rounding left.</summary>
    private static IEnumerable<decimal> CageKgs(decimal kg, decimal cageCount)
    {
        var count = (int)Math.Clamp(Math.Ceiling(cageCount), 1m, 50m);
        var each = decimal.Round(kg / count, 3, MidpointRounding.ToZero);
        for (var i = 1; i < count; i++)
        {
            yield return each;
        }

        yield return kg - each * (count - 1);
    }
}
