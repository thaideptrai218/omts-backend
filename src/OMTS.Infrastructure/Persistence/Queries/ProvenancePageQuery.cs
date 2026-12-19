using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Traceability.Origin;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;

namespace OMTS.Infrastructure.Persistence.Queries;

/// <summary>
/// ORIGIN-01 reads. Each projects only the fields the page shows (BR-ORIGIN-01: the customer, prices and kg are never read), in one query whatever the number of lots. An invoice that a sales
/// return stands on has no lot to show (BR-ORIGIN-05, CLAIM-03); a cancelled return lists them again, as the flag asks for one that stands.
/// </summary>
internal sealed class ProvenancePageQuery(OmtsDbContext db) : IProvenancePageQuery
{
    public async Task<ProvenanceInvoiceRow?> FindInvoiceAsync(string qrToken, CancellationToken cancellationToken)
    {
        var found = await db.SalesInvoices.AsNoTracking()
            .Where(i => i.QrToken == qrToken)
            .Select(i => new
            {
                i.QrToken,
                Row = new ProvenanceInvoiceRow(
                    i.Code,
                    i.InvoiceDate,
                    i.StatusId == StatusIds.SalesInvoice.Cancelled,
                    i.Lines.OrderBy(l => l.LineNumber).Select(l => new ProvenanceInvoiceLineRow(
                        l.LineNumber, l.HarvestLotId, l.Product.Name,
                        l.WeighingSheet == null ? null : l.WeighingSheet.Code,
                        l.WeighingSheet == null ? null : l.WeighingSheet.WeighedAt)).ToList(),
                    i.Returns.Any(r => r.StatusId == StatusIds.SalesReturn.Recorded)),
            })
            .FirstOrDefaultAsync(cancellationToken);

        // SQL Server compares without case: only the exact token opens the page, so the 128 bits are not cut down (BR-TRACE-02).
        return found is not null && string.Equals(found.QrToken, qrToken, StringComparison.Ordinal) ? found.Row : null;
    }

    public async Task<IReadOnlyList<ProvenanceLotRow>> LotsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.HarvestLots.AsNoTracking().AsSplitQuery()
                .Where(l => ids.Contains(l.Id))
                .Select(l => new ProvenanceLotRow(
                    l.Id,
                    l.LotCode,
                    l.HarvestDate,
                    l.PublishedAt,
                    l.WithdrawnAt,
                    l.Raft.Code,
                    l.Raft.Latitude,
                    l.Raft.Longitude,
                    l.Raft.Zone.Name,
                    l.Raft.Zone.Latitude,
                    l.Raft.Zone.Longitude,
                    l.Photos.OrderBy(p => p.SortOrder).Select(p => p.FileKey).ToList(),
                    l.Raft.Photos.OrderBy(p => p.SortOrder).Select(p => p.FileKey).ToList(),
                    l.Raft.Zone.BoundaryGeoJson,
                    l.Raft.Zone.Location))
                .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProvenanceSeedingRow>> SeedingsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await (
                from lane in db.HarvestLotLanes.AsNoTracking()
                where ids.Contains(lane.LotId)
                from seeded in db.SeedingRecordLanes.AsNoTracking()
                // Only the sessions of this lot's own cycle, on or before its harvest day: a later reseeding of the lane is another batch.
                where seeded.LaneId == lane.LaneId && seeded.SeedingRecord.CycleId == lane.Lot.CycleId && seeded.SeedingRecord.SeedingDate <= lane.Lot.HarvestDate
                select new
                {
                    lane.LotId,
                    seeded.SeedingRecord.SeedingDate,
                    ItemName = seeded.SeedingRecord.SeedLotLine.Item == null ? string.Empty : seeded.SeedingRecord.SeedLotLine.Item.Name,
                    SupplierName = seeded.SeedingRecord.SeedLotLine.Receipt.Supplier.Name,
                    seeded.SeedingRecord.SeedLotLine.Receipt.Code,
                    seeded.SeedingRecord.SeedLotLine.LineNumber,
                    seeded.SeedingRecord.SeedLotLine.Receipt.ReceiptDate,
                    IsOrganization = seeded.SeedingRecord.SeedLotLine.Receipt.Supplier.InvoiceBuyerType == InvoiceBuyerType.Organization,
                    seeded.SeedingRecord.SeedLotLine.Receipt.Supplier.TaxCode,
                    seeded.SeedingRecord.SeedLotLine.Receipt.Supplier.Address,
                    seeded.SeedingRecord.SeedLotLine.Receipt.Supplier.Ward,
                    seeded.SeedingRecord.SeedLotLine.Receipt.Supplier.Province,
                    seeded.Lane.LaneNumber,
                })
            .Distinct()
            .ToListAsync(cancellationToken);
        return rows.Select(r => new ProvenanceSeedingRow(
                r.LotId, r.SeedingDate, r.ItemName, r.SupplierName,
                new ProvenanceSeedSourceRow(r.Code, r.LineNumber, r.ReceiptDate, r.IsOrganization, r.TaxCode, r.Address, r.Ward, r.Province),
                r.LaneNumber))
            .ToList();
    }

    /// <summary>The rows of one lot are read on their own: an invoice names only a few lots.</summary>
    public async Task<IReadOnlyList<ProvenanceFarmRow>> FarmsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken)
    {
        var ids = lotIds.Distinct().ToList();
        var lots = await db.HarvestLots.AsNoTracking()
            .Where(l => ids.Contains(l.Id))
            .Select(l => new
            {
                l.Id, l.RaftId, l.CycleId, l.HarvestDate, CycleStart = l.Cycle.StartDate, l.Raft.Zone.Area, l.Raft.LengthM, l.Raft.WidthM,
                RaftLanes = l.Raft.Lanes.Count,
            })
            .ToListAsync(cancellationToken);
        var farms = new List<ProvenanceFarmRow>();
        foreach (var lot in lots)
        {
            var lanes = await db.HarvestLotLanes.AsNoTracking().Where(l => l.LotId == lot.Id).Select(l => l.LaneId).ToListAsync(cancellationToken);
            var sessions = await db.SeedingRecordLanes.AsNoTracking()
                .Where(s => lanes.Contains(s.LaneId) && s.SeedingRecord.CycleId == lot.CycleId && s.SeedingRecord.SeedingDate <= lot.HarvestDate)
                .Select(s => new { s.SeedingRecordId, s.SeedingRecord.SeedingDate, s.SeedingRecord.NurseryBatchId })
                .Distinct()
                .ToListAsync(cancellationToken);
            var sessionIds = sessions.Select(s => s.SeedingRecordId).ToList();
            var seedingPhotos = await db.SeedingRecords.AsNoTracking()
                .Where(r => sessionIds.Contains(r.Id))
                .OrderBy(r => r.SeedingDate)
                .Select(r => new { r.SeedingDate, Keys = r.Photos.OrderBy(p => p.SortOrder).Select(p => p.FileKey).ToList() })
                .ToListAsync(cancellationToken);
            var care = await db.CultivationLogs.AsNoTracking()
                .Where(c => c.RaftId == lot.RaftId && c.CycleId == lot.CycleId && c.VisitDate <= lot.HarvestDate)
                .OrderByDescending(c => c.VisitDate)
                .Take(30)
                .Select(c => new { c.VisitDate, c.LogType, Keys = c.Photos.OrderBy(p => p.SortOrder).Select(p => p.FileKey).ToList() })
                .ToListAsync(cancellationToken);
            var from = BusinessClock.FromLocal(lot.CycleStart.ToDateTime(TimeOnly.MinValue));
            var to = BusinessClock.FromLocal(lot.HarvestDate.AddDays(1).ToDateTime(TimeOnly.MinValue));
            var water = await db.WaterMeasurements.AsNoTracking()
                .Where(m => m.RaftId == lot.RaftId && m.StatusId == StatusIds.WaterMeasurement.Active && m.MeasuredAt >= from && m.MeasuredAt < to)
                .OrderByDescending(m => m.MeasuredAt)
                .Take(30)
                .Select(m => new { m.MeasuredAt, m.Ph, m.Salinity, m.Temperature, m.ThresholdExceeded })
                .ToListAsync(cancellationToken);
            var batchIds = sessions.Where(s => s.NurseryBatchId != null).Select(s => s.NurseryBatchId!.Value).Distinct().ToList();
            var nurseries = await db.NurseryBatches.AsNoTracking()
                .Where(b => batchIds.Contains(b.Id) && b.StatusId != StatusIds.NurseryBatch.Cancelled)
                .OrderBy(b => b.StartDate)
                .Select(b => new ProvenanceNurseryRow(
                    b.StartDate, b.CompletedOn, b.Photos.OrderBy(p => p.TypeId).ThenBy(p => p.SortOrder).Select(p => p.FileKey).ToList(), b.Code, b.Zone.Name))
                .ToListAsync(cancellationToken);
            farms.Add(new ProvenanceFarmRow(
                lot.Id, lot.Area, lot.LengthM, lot.WidthM, lot.RaftLanes, lanes.Count,
                seedingPhotos.Select(s => new ProvenanceSeedingPhotoRow(s.SeedingDate, s.Keys)).ToList(),
                care.OrderBy(c => c.VisitDate).Select(c => new ProvenanceCareRow(c.VisitDate, c.LogType, c.Keys)).ToList(),
                water.OrderBy(m => m.MeasuredAt).Select(m => new ProvenanceWater(BusinessClock.ToBusinessDate(m.MeasuredAt), m.Ph, m.Salinity, m.Temperature, !m.ThresholdExceeded)).ToList(),
                nurseries));
        }

        return farms;
    }
}
