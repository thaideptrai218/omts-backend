using System.Text.Json.Nodes;
using OMTS.Application.Features.Audit.Models;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>The audit rows of a lot (GBR-02): the record code is the lot code. The values hold lane numbers and storage keys, as a reader of the log knows them.</summary>
public static class HarvestLotAudit
{
    public const string Created = "HarvestLot.Created";
    public const string Corrected = "HarvestLot.Corrected";
    public const string Removed = "HarvestLot.Removed";
    public const string Closed = "HarvestLot.Closed";
    public const string Reopened = "HarvestLot.Reopened";
    public const string Weighed = "HarvestLot.Weighed";
    public const string Reweighed = "HarvestLot.Reweighed";
    public const string WeighingAgreed = "HarvestLot.WeighingAgreed";
    public const string WeighingDisputed = "HarvestLot.WeighingDisputed";
    public const string WeighingClosed = "HarvestLot.WeighingClosed";
    public const string WeighingClosedOnBehalf = "HarvestLot.WeighingClosedOnBehalf";
    public const string WeighingReopened = "HarvestLot.WeighingReopened";
    public const string SheetCreated = "HarvestLot.SheetCreated";
    public const string SheetOrderChanged = "HarvestLot.SheetOrderChanged";
    public const string SheetOrderDetached = "HarvestLot.SheetOrderDetached";
    public const string SheetDeleted = "HarvestLot.SheetDeleted";
    public const string CageMoved = "HarvestLot.CageMoved";
    public const string RecordType = nameof(HarvestLot);

    /// <param name="zoneId">The zone of the raft of the lot.</param>
    internal static AuditEntry Entry(string action, HarvestLot lot, Guid zoneId) => new(action, RecordType)
    {
        RecordId = lot.Id, RecordCode = lot.LotCode, ZoneId = zoneId,
    };

    /// <summary>The lot with its lanes.</summary>
    internal static object Snapshot(HarvestLot lot, bool alwaysNameCrew = false) =>
        // The crew (decision of 12/11/2026) is named only when the lot has one, so a lot with none reads exactly as before.
        alwaysNameCrew || lot.Crew.Count > 0
            ? (object)new
            {
                lot.LotCode,
                lot.HarvestedAt,
                lot.HarvestDate,
                Lanes = lot.Lanes.Select(l => l.Lane.LaneNumber).Order().ToList(),
                FinishedLanes = lot.Lanes.Where(l => l.IsFinished).Select(l => l.Lane.LaneNumber).Order().ToList(),
                LanePercents = LanePercents(lot),
                lot.CageCount,
                lot.KgPerCage,
                lot.EstimatedKg,
                lot.OverPlanReason,
                Photos = lot.Photos.OrderBy(p => p.SortOrder).Select(p => p.FileKey).ToList(),
                ProductLines = HarvestLotProductLineService.Snapshot(lot),
                Crew = Workforce.RecordCrewService.AuditNames(lot.Crew),
            }
            : new
            {
                lot.LotCode,
                lot.HarvestedAt,
                lot.HarvestDate,
                Lanes = lot.Lanes.Select(l => l.Lane.LaneNumber).Order().ToList(),
                FinishedLanes = lot.Lanes.Where(l => l.IsFinished).Select(l => l.Lane.LaneNumber).Order().ToList(),
                LanePercents = LanePercents(lot),
                lot.CageCount,
                lot.KgPerCage,
                lot.EstimatedKg,
                lot.OverPlanReason,
                Photos = lot.Photos.OrderBy(p => p.SortOrder).Select(p => p.FileKey).ToList(),
                ProductLines = HarvestLotProductLineService.Snapshot(lot),
            };

    /// <summary>The share each lane took, as "lane: percent%" in lane order; "-" when nobody entered it.</summary>
    private static List<string> LanePercents(HarvestLot lot) => lot.Lanes
        .OrderBy(l => l.Lane.LaneNumber)
        .Select(l => $"{l.Lane.LaneNumber}: {(l.HarvestedPercent is { } p ? p.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "%" : "-")}")
        .ToList();

    /// <summary>The changed values of a correction; a Published lot is named, as its page shows the correction at once (BR-TRACE-05).</summary>
    internal static JsonObject WithAffectedPublishedLot(JsonObject changedAfter, HarvestLot lot)
    {
        if (lot.OriginState == HarvestLotOriginState.Published)
        {
            changedAfter["AffectedPublishedLotCodes"] = new JsonArray(lot.LotCode);
        }

        return changedAfter;
    }

    /// <summary>The weighing of the lot and of the sheet being completed, before and after a weighing: the kg of the lot, of the sheet and of each line, and when.</summary>
    internal static object WeighingFacts(HarvestLot lot, HarvestLotWeighingSheet sheet, string status) => new
    {
        Status = status,
        Sheet = sheet.Code,
        SheetKg = sheet.WeighedKg,
        SheetWeighedAt = sheet.WeighedAt,
        lot.WeighedKg,
        lot.WeighedAt,
        lot.WeighedOn,
        WeighedLines = lot.ProductLines.OrderBy(l => l.LineNumber).Select(l => new { l.ProductId, l.WeighedKg }).ToList(),
    };

    /// <summary>The close facts of the lot, before and after a close or reopen.</summary>
    internal static object CloseFacts(HarvestLot lot, string status) => new
    {
        Status = status, lot.CloseDate, lot.LeftoverKg, lot.CloseReason, lot.ClosedBySalesInvoiceId, lot.ReopenedOn,
    };
}
