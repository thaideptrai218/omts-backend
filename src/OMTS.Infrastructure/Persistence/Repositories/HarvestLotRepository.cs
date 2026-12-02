using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Models;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Purchasing;
using OMTS.Application.Features.Traceability.Publishing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Repositories;

internal sealed partial class HarvestLotRepository(OmtsDbContext db) : IHarvestLotRepository
{
    public Task<HarvestLot?> GetForEditAsync(Guid lotId, CancellationToken cancellationToken) =>
        WithAll(db.HarvestLots).FirstOrDefaultAsync(l => l.Id == lotId, cancellationToken);

    public Task<HarvestLot?> GetAsync(Guid lotId, CancellationToken cancellationToken) =>
        WithAll(db.HarvestLots.AsNoTracking()).FirstOrDefaultAsync(l => l.Id == lotId, cancellationToken);

    public Task<HarvestLot?> GetHeaderAsync(Guid lotId, CancellationToken cancellationToken) =>
        db.HarvestLots.AsNoTracking().Include(l => l.Raft).ThenInclude(r => r.Zone).FirstOrDefaultAsync(l => l.Id == lotId, cancellationToken);

    public Task<HarvestLot?> GetForTraceAsync(Guid lotId, CancellationToken cancellationToken) =>
        db.HarvestLots.AsNoTracking()
            .Include(l => l.Lanes).ThenInclude(l => l.Lane)
            .Include(l => l.Cycle)
            .Include(l => l.Raft).ThenInclude(r => r.Zone)
            .AsSplitQuery()
            .FirstOrDefaultAsync(l => l.Id == lotId, cancellationToken);

    public async Task<IReadOnlyList<HarvestLot>> ListByCycleAsync(Guid cycleId, CancellationToken cancellationToken) =>
        await db.HarvestLots.AsNoTracking().Include(l => l.Lanes).ThenInclude(l => l.Lane).Include(l => l.Crew).ThenInclude(c => c.Employee)
            .Include(l => l.ProductLines).ThenInclude(p => p.Product)
            .Where(l => l.CycleId == cycleId)
            .OrderByDescending(l => l.HarvestedAt)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LaneHarvest>> LaneHarvestsAsync(Guid cycleId, CancellationToken cancellationToken) =>
        await db.HarvestLotLanes.AsNoTracking()
            .Where(l => l.Lot.CycleId == cycleId)
            .Select(l => new LaneHarvest(cycleId, l.LaneId, l.Lot.HarvestDate, l.IsFinished, l.HarvestedPercent, l.Lot.HarvestedAt, l.LotId))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LaneHarvest>> LaneHarvestsOfCyclesAsync(IReadOnlyCollection<Guid> cycleIds, CancellationToken cancellationToken)
    {
        var ids = cycleIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.HarvestLotLanes.AsNoTracking()
                .Where(l => ids.Contains(l.Lot.CycleId))
                .Select(l => new LaneHarvest(l.Lot.CycleId, l.LaneId, l.Lot.HarvestDate, l.IsFinished, l.HarvestedPercent, l.Lot.HarvestedAt, l.LotId))
                .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<HarvestLotLane>> ListOfLaneAsync(Guid cycleId, Guid laneId, CancellationToken cancellationToken) =>
        await db.HarvestLotLanes.AsNoTracking().Include(l => l.Lot)
            .Where(l => l.LaneId == laneId && l.Lot.CycleId == cycleId)
            .OrderByDescending(l => l.Lot.HarvestedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestLotLane>> ListOfLanesAsync(Guid cycleId, IReadOnlyCollection<Guid> laneIds, CancellationToken cancellationToken)
    {
        var ids = laneIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.HarvestLotLanes.AsNoTracking().Include(l => l.Lot)
                .Where(l => ids.Contains(l.LaneId) && l.Lot.CycleId == cycleId)
                .OrderByDescending(l => l.Lot.HarvestedAt)
                .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, HarvestLot>> ListWithLanesForEditAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, HarvestLot>()
            : await db.HarvestLots.Include(l => l.Lanes).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
    }

    public async Task<IReadOnlyList<OMTS.Application.Features.Workforce.CrewDay>> ListCrewDaysAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken) =>
        lotIds.Count == 0
            ? []
            : await db.HarvestRecordEmployees.AsNoTracking().Where(c => lotIds.Contains(c.LotId))
                .Select(c => new OMTS.Application.Features.Workforce.CrewDay(c.EmployeeId, c.Lot.HarvestDate)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<LotLaneFact>> LaneFactsAsync(Guid cycleId, CancellationToken cancellationToken) =>
        await db.HarvestLotLanes.AsNoTracking()
            .Where(l => l.Lot.CycleId == cycleId)
            .Select(l => new LotLaneFact(l.LotId, l.LaneId, l.Lot.HarvestDate, l.Lot.HarvestedAt, l.IsFinished, l.HarvestedPercent))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> CodesFromAsync(string baseCode, CancellationToken cancellationToken)
    {
        var withSuffix = $"{baseCode}-";
        var inUse = await db.HarvestLots.AsNoTracking()
            .Where(l => l.LotCode == baseCode || l.LotCode.StartsWith(withSuffix))
            .Select(l => l.LotCode)
            .ToListAsync(cancellationToken);
        var everGiven = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Action == HarvestLotAudit.Created && e.RecordCode != null && (e.RecordCode == baseCode || e.RecordCode.StartsWith(withSuffix)))
            .Select(e => e.RecordCode!)
            .ToListAsync(cancellationToken);
        return [.. inUse, .. everGiven];
    }

    public async Task<IReadOnlyList<HarvestLot>> ListForSaleAsync(IReadOnlyCollection<Guid>? zoneIds, CancellationToken cancellationToken)
    {
        var forSale = ForSale(db.HarvestLots.AsNoTracking());
        if (zoneIds is not null)
        {
            var ids = zoneIds.ToList();
            forSale = forSale.Where(l => ids.Contains(l.Raft.ZoneId));
        }

        return await forSale
            .Include(l => l.Raft).ThenInclude(r => r.Zone)
            .Include(l => l.ProductLines).ThenInclude(p => p.Product)
            .OrderByDescending(l => l.HarvestedAt).ThenBy(l => l.LotCode)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<HarvestLot>> ListForInvoiceAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        // The product lines say whether the lot was split per product, which decides whether a sale of it writes the product ledger.
        return await db.HarvestLots.Include(l => l.Raft).ThenInclude(r => r.Zone).Include(l => l.ProductLines).Where(l => ids.Contains(l.Id)).AsSplitQuery().ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LotLaneSeedLot>> LaneSeedLotsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        var lanes = await db.HarvestLotLanes.AsNoTracking()
            .Where(l => ids.Contains(l.LotId))
            .Select(l => new { l.LotId, l.LaneId, l.Lane.LaneNumber, l.Lot.CycleId })
            .ToListAsync(cancellationToken);
        var cycleIds = lanes.Select(l => l.CycleId).Distinct().ToList();
        var laneIds = lanes.Select(l => l.LaneId).Distinct().ToList();
        var sessions = (await db.SeedingRecordLanes.AsNoTracking()
                .Where(s => cycleIds.Contains(s.SeedingRecord.CycleId) && laneIds.Contains(s.LaneId))
                .Select(s => new
                {
                    s.SeedingRecord.CycleId,
                    s.LaneId,
                    ReceiptCode = s.SeedingRecord.SeedLotLine.Receipt.Code,
                    s.SeedingRecord.SeedLotLine.LineNumber,
                    Completed = s.SeedingRecord.SeedLotLine.Receipt.StatusId == StatusIds.PurchaseReceipt.Completed,
                })
                .ToListAsync(cancellationToken))
            .ToLookup(s => (s.CycleId, s.LaneId));
        var rows = new List<LotLaneSeedLot>();
        foreach (var lane in lanes)
        {
            var seeded = sessions[(lane.CycleId, lane.LaneId)].ToList();
            rows.AddRange(seeded.Count == 0
                ? [new LotLaneSeedLot(lane.LotId, lane.LaneNumber, null, false)]
                : seeded.Select(s => new LotLaneSeedLot(lane.LotId, lane.LaneNumber, DocumentCodes.SeedLotCode(s.ReceiptCode, s.LineNumber), s.Completed)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<HarvestYieldLotRow>> ListForYieldAsync(IReadOnlyCollection<Guid>? zoneIds, DateOnly from, DateOnly to, bool wholeCycles, CancellationToken cancellationToken)
    {
        var inZones = db.HarvestLots.AsNoTracking();
        if (zoneIds is not null)
        {
            var ids = zoneIds.ToList();
            inZones = inZones.Where(l => ids.Contains(l.Raft.ZoneId));
        }

        var inPeriod = inZones.Where(l => l.HarvestDate >= from && l.HarvestDate <= to);
        // A cycle belongs to one raft, so all of its lots are in the zones of the lot found in the period.
        var chosen = wholeCycles ? inZones.Where(l => inPeriod.Select(p => p.CycleId).Contains(l.CycleId)) : inPeriod;
        return await chosen
            .Select(l => new HarvestYieldLotRow(
                l.Id, l.LotCode, l.HarvestedAt, l.HarvestDate, l.RaftId, l.Raft.Code, l.Raft.ZoneId, l.Raft.Zone.Code, l.Raft.Zone.Name, l.StatusId, l.EstimatedKg, l.CageCount, l.WeighedKg, l.LeftoverKg,
                new HarvestYieldCycleRow(l.CycleId, l.Cycle.StartDate, l.Cycle.CloseDate, l.Cycle.StatusId, l.Cycle.TargetYieldKg)))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, decimal>> KgByCycleAsync(IReadOnlyCollection<Guid> cycleIds, CancellationToken cancellationToken)
    {
        var rows = await db.HarvestLots.AsNoTracking()
            .Where(l => cycleIds.Contains(l.CycleId))
            .Select(l => new { l.CycleId, l.EstimatedKg })
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.CycleId).ToDictionary(g => g.Key, g => g.Sum(r => r.EstimatedKg));
    }

    public Task<int> CountForSaleAsync(Guid? zoneId, CancellationToken cancellationToken)
    {
        var forSale = ForSale(db.HarvestLots.AsNoTracking());
        return (zoneId is { } id ? forSale.Where(l => l.Raft.ZoneId == id) : forSale).CountAsync(cancellationToken);
    }

    public Task<DateOnly?> LastHarvestDateAsync(Guid cycleId, CancellationToken cancellationToken) =>
        db.HarvestLots.AsNoTracking()
            .Where(l => l.CycleId == cycleId)
            .OrderByDescending(l => l.HarvestDate)
            .Select(l => (DateOnly?)l.HarvestDate)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<int> CountForSaleSinceAtMostAsync(DateOnly lastDay, CancellationToken cancellationToken) =>
        ForSale(db.HarvestLots.AsNoTracking()).CountAsync(l => (l.ReopenedOn ?? l.WeighedOn ?? l.HarvestDate) <= lastDay, cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListForSaleSinceAtMostAsync(DateOnly lastDay, CancellationToken cancellationToken) =>
        await ForSale(db.HarvestLots.AsNoTracking())
            .Where(l => (l.ReopenedOn ?? l.WeighedOn ?? l.HarvestDate) <= lastDay)
            .OrderBy(l => l.ReopenedOn ?? l.WeighedOn ?? l.HarvestDate).ThenBy(l => l.LotCode)
            .Select(l => l.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestLotProductLine>> ProductLinesOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.HarvestLotProductLines.AsNoTracking().Include(p => p.Product).Where(p => ids.Contains(p.LotId)).OrderBy(p => p.LotId).ThenBy(p => p.LineNumber).ToListAsync(cancellationToken);
    }

    public void Add(HarvestLot lot) => db.HarvestLots.Add(lot);

    public void Remove(HarvestLot lot)
    {
        db.HarvestLotLanes.RemoveRange(lot.Lanes);
        db.HarvestLotPhotos.RemoveRange(lot.Photos);
        db.HarvestLotProductLines.RemoveRange(lot.ProductLines);
        db.HarvestRecordEmployees.RemoveRange(lot.Crew);
        db.HarvestLotCages.RemoveRange(lot.Cages);
        db.HarvestLotTraderCages.RemoveRange(lot.TraderCages);
        db.HarvestLotCageDisputes.RemoveRange(lot.CageDisputes);
        db.HarvestLots.Remove(lot);
    }

    public void AddProductLine(HarvestLotProductLine line) => db.HarvestLotProductLines.Add(line);

    public void RemoveProductLine(HarvestLotProductLine line) => db.HarvestLotProductLines.Remove(line);

    public void AddLane(HarvestLotLane lane) => db.HarvestLotLanes.Add(lane);

    public void RemoveLane(HarvestLotLane lane) => db.HarvestLotLanes.Remove(lane);

    public void AddPhoto(HarvestLotPhoto photo) => db.HarvestLotPhotos.Add(photo);

    public void RemovePhoto(HarvestLotPhoto photo) => db.HarvestLotPhotos.Remove(photo);

    public void AddCage(HarvestLotCage cage) => db.HarvestLotCages.Add(cage);

    public void RemoveCage(HarvestLotCage cage) => db.HarvestLotCages.Remove(cage);

    public void AddTraderCage(HarvestLotTraderCage cage) => db.HarvestLotTraderCages.Add(cage);

    public void RemoveTraderCage(HarvestLotTraderCage cage) => db.HarvestLotTraderCages.Remove(cage);

    public void AddCageDispute(HarvestLotCageDispute dispute) => db.HarvestLotCageDisputes.Add(dispute);

    public async Task<IReadOnlyDictionary<Guid, HarvestLotOrders>> OrdersOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var rows = await db.HarvestLots.AsNoTracking()
            .Where(l => lotIds.Contains(l.Id) && l.HarvestPlanLineId != null)
            .SelectMany(l => l.HarvestPlanLine!.Plan.Orders
                .Where(o => o.Order.StatusId != StatusIds.SalesOrder.Cancelled)
                .Select(o => new
                {
                    LotId = l.Id,
                    o.Order.Code,
                    AccountId = o.Order.Customer == null ? null : o.Order.Customer.AccountId,
                    Name = o.Order.Customer == null ? null : o.Order.Customer.Name,
                    UnacceptedRequestCode = o.Order.PurchaseRequest != null
                        && (o.Order.PurchaseRequest.StatusId == StatusIds.PurchaseRequest.AwaitingResponse
                            || o.Order.PurchaseRequest.StatusId == StatusIds.PurchaseRequest.AwaitingStaff
                            || o.Order.PurchaseRequest.StatusId == StatusIds.PurchaseRequest.AwaitingTraderAgreement)
                        ? o.Order.PurchaseRequest.Code
                        : null,
                }))
            .ToListAsync(cancellationToken);

        return lotIds.Distinct().ToDictionary(id => id, id =>
        {
            var mine = rows.Where(r => r.LotId == id).ToList();
            return mine.Count == 0
                ? HarvestLotOrders.None(id)
                : new HarvestLotOrders(
                    id,
                    [.. mine.Select(r => r.Code).Distinct().Order(StringComparer.Ordinal)],
                    [.. mine.Where(r => r.AccountId is not null).GroupBy(r => r.AccountId!.Value).Select(g => new HarvestLotTrader(g.Key, g.First().Name ?? string.Empty))],
                    [.. mine.Select(r => r.UnacceptedRequestCode).OfType<string>().Distinct().Order(StringComparer.Ordinal)]);
        });
    }

    public async Task<IReadOnlyList<LotOpenOrder>> OpenOrdersOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken) =>
        await db.HarvestLots.AsNoTracking()
            .Where(l => lotIds.Contains(l.Id) && l.HarvestPlanLineId != null)
            .SelectMany(l => l.HarvestPlanLine!.Plan.Orders
                .Where(o => o.Order.StatusId == StatusIds.SalesOrder.Draft || o.Order.StatusId == StatusIds.SalesOrder.Delivering)
                .Select(o => new LotOpenOrder(l.Id, o.OrderId, o.Order.Code)))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestLotCage>> CagesOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken) =>
        await db.HarvestLotCages.AsNoTracking().Where(c => lotIds.Contains(c.LotId)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestLot>> ListForWeighingStageAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken) =>
        await db.HarvestLots.AsNoTracking()
            .Where(l => lotIds.Contains(l.Id))
            .Include(l => l.ProductLines)
            .Include(l => l.Cages)
            .Include(l => l.CageDisputes)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HarvestLot>> ListOfTraderAsync(Guid traderAccountId, CancellationToken cancellationToken) =>
        await db.HarvestLots.AsNoTracking()
            .Where(l => l.HarvestPlanLineId != null
                && l.HarvestPlanLine!.Plan.Orders.Any(o => o.Order.StatusId != StatusIds.SalesOrder.Cancelled && o.Order.Customer != null && o.Order.Customer.AccountId == traderAccountId)
                && !l.HarvestPlanLine!.Plan.Orders.Any(o => o.Order.StatusId != StatusIds.SalesOrder.Cancelled && o.Order.Customer != null
                    && o.Order.Customer.AccountId != null && o.Order.Customer.AccountId != traderAccountId))
            .Include(l => l.ProductLines).ThenInclude(p => p.Product)
            .Include(l => l.Cages)
            .Include(l => l.TraderCages)
            .Include(l => l.CageDisputes)
            .OrderByDescending(l => l.HarvestedAt)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

    private static IQueryable<HarvestLot> ForSale(IQueryable<HarvestLot> lots) =>
        lots.Where(l => l.StatusId == StatusIds.HarvestLot.Open || l.StatusId == StatusIds.HarvestLot.Reopened);

    private static IQueryable<HarvestLot> WithAll(IQueryable<HarvestLot> lots) =>
        lots.Include(l => l.Lanes).ThenInclude(l => l.Lane)
            .Include(l => l.Photos)
            .Include(l => l.Crew).ThenInclude(c => c.Employee)
            .Include(l => l.Cycle)
            .Include(l => l.ProductLines).ThenInclude(p => p.Product)
            .Include(l => l.Cages)
            .Include(l => l.TraderCages)
            .Include(l => l.CageDisputes)
            .Include(l => l.Raft).ThenInclude(r => r.Zone)
            .AsSplitQuery();
}
