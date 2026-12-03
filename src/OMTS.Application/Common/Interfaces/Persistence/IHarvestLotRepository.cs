using OMTS.Application.Common.Models;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Traceability.Publishing;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Common.Interfaces.Persistence;

/// <summary>Filters of the harvest lot list; null means "any". A caller who sees only some zones passes them in <see cref="ZoneIds"/>. The period is on the harvest date.</summary>
/// <param name="Weighed">True: lots with a weighing; false: lots waiting for it.</param>
/// <param name="CloseReason">Closed lots with this reason.</param>
/// <param name="HasPlan">True: lots recorded from a harvest plan; false: lots outside a plan.</param>
/// <param name="Search">Text in the lot code or the code of its harvest plan.</param>
/// <param name="Disputed">True: lots not Closed whose trader reported wrong cages that wait for the cooperative (<see cref="LotWeighingStage.AwaitingCooperative"/>); false: the others.</param>
public sealed record HarvestLotFilter(
    DateOnly? From, DateOnly? To, Guid? ZoneId, IReadOnlySet<Guid>? ZoneIds, Guid? RaftId, Guid? ProductId, int? StatusId, bool? Weighed, HarvestLotCloseReason? CloseReason, bool? HasPlan, string? Search,
    bool? Disputed = null);

/// <summary>A lot of the list with the names the list shows; the figures come from the sales side.</summary>
public sealed record HarvestLotListRow(
    Guid Id, string LotCode, DateTimeOffset HarvestedAt, DateOnly HarvestDate, Guid ZoneId, string ZoneCode, Guid RaftId, string RaftCode, Guid CycleId, decimal CageCount, decimal EstimatedKg,
    decimal? WeighedKg, DateTimeOffset? WeighedAt, int StatusId, HarvestLotCloseReason? CloseReason, DateOnly? CloseDate, decimal? LeftoverKg, Guid RecordedByAccountId);

/// <summary>The cycle of a lot of the yield report: the columns the report reads.</summary>
public sealed record HarvestYieldCycleRow(Guid Id, DateOnly StartDate, DateOnly? CloseDate, int StatusId, decimal? TargetYieldKg);

/// <summary>A lot of the yield report with its raft, zone and cycle: only the columns the report reads, never the whole entities.</summary>
public sealed record HarvestYieldLotRow(
    Guid Id, string LotCode, DateTimeOffset HarvestedAt, DateOnly HarvestDate, Guid RaftId, string RaftCode, Guid ZoneId, string ZoneCode, string ZoneName, int StatusId, decimal EstimatedKg, decimal CageCount,
    decimal? WeighedKg, decimal? LeftoverKg, HarvestYieldCycleRow Cycle)
{
    public Guid CycleId => Cycle.Id;
}

/// <summary>How the lot list is ordered; the lot code then breaks every tie.</summary>
public enum HarvestLotSort
{
    Code,
    HarvestedAt,
    RemainingKg,
}

/// <summary>The count and the sums of every lot the filters match; the sold, remaining and lost kg are worked out by the same rules as <see cref="HarvestLotFigures"/>.</summary>
public sealed record HarvestLotListSums(int Count, decimal CageCount, decimal EstimatedKg, decimal WeighedKg, decimal SoldKg, decimal RemainingKg, decimal LostKg)
{
    public static readonly HarvestLotListSums None = new(0, 0m, 0m, 0m, 0m, 0m, 0m);
}

public interface IHarvestLotRepository
{
    /// <summary>The lot with its lanes, photos, product lines, weighing sheets (with their cages, the trader's cages, the reports, the order, its customer and its purchase request), cycle, raft and zone, tracked for editing.</summary>
    Task<HarvestLot?> GetForEditAsync(Guid lotId, CancellationToken cancellationToken);

    /// <summary>The same, read only.</summary>
    Task<HarvestLot?> GetAsync(Guid lotId, CancellationToken cancellationToken);

    /// <summary>The lot itself with its raft and zone, read only, in one query: for a read that needs only the lot's own values, its raft or its zone.</summary>
    Task<HarvestLot?> GetHeaderAsync(Guid lotId, CancellationToken cancellationToken);

    /// <summary>The lot that holds the sheet, as <see cref="GetForEditAsync"/>; null when no lot has a sheet of this id.</summary>
    Task<HarvestLot?> GetForEditBySheetAsync(Guid sheetId, CancellationToken cancellationToken);

    /// <summary>The same, read only.</summary>
    Task<HarvestLot?> GetBySheetAsync(Guid sheetId, CancellationToken cancellationToken);

    /// <summary>The lot with its lanes, cycle, raft and zone, read only: what the trace of a lot is built from.</summary>
    Task<HarvestLot?> GetForTraceAsync(Guid lotId, CancellationToken cancellationToken);

    /// <summary>The lots of a cycle with their lanes, read only, the latest harvest first.</summary>
    Task<IReadOnlyList<HarvestLot>> ListByCycleAsync(Guid cycleId, CancellationToken cancellationToken);

    /// <summary>Each lane of each lot of the cycle with its date: what the lane states are worked out from (BR-FARM-03).</summary>
    Task<IReadOnlyList<LaneHarvest>> LaneHarvestsAsync(Guid cycleId, CancellationToken cancellationToken);

    /// <summary>The same for several cycles in one read; each row carries its cycle.</summary>
    Task<IReadOnlyList<LaneHarvest>> LaneHarvestsOfCyclesAsync(IReadOnlyCollection<Guid> cycleIds, CancellationToken cancellationToken);

    /// <summary>The lots of the cycle that include the lane (CYCLE-05.0 step 3), each with its lot, read only, the latest harvest first.</summary>
    Task<IReadOnlyList<HarvestLotLane>> ListOfLaneAsync(Guid cycleId, Guid laneId, CancellationToken cancellationToken);

    /// <summary>The same for several lanes of the cycle in one read, the latest harvest first; each row carries its lane.</summary>
    Task<IReadOnlyList<HarvestLotLane>> ListOfLanesAsync(Guid cycleId, IReadOnlyCollection<Guid> laneIds, CancellationToken cancellationToken);

    /// <summary>The lots with their lane rows only, tracked, in one read: what finishing lanes changes. A lot found once serves every lane of it.</summary>
    Task<IReadOnlyDictionary<Guid, HarvestLot>> ListWithLanesForEditAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>The employees named on these lots, each with the harvest date of its lot, read only.</summary>
    Task<IReadOnlyList<Features.Workforce.CrewDay>> ListCrewDaysAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>Each lane of each lot of the cycle with its lot and time: what a correction of one of the lots is checked against (BR-HARVEST-01).</summary>
    Task<IReadOnlyList<LotLaneFact>> LaneFactsAsync(Guid cycleId, CancellationToken cancellationToken);

    /// <summary>
    /// The lot codes ever given from <paramref name="baseCode"/>, the code itself and those with a suffix: the lots there are, and through their <c>HarvestLot.Created</c> audit rows,
    /// which commit with the lot and are never deleted, the lots removed since. So a removed code is not given again (PM default).
    /// </summary>
    Task<IReadOnlyList<string>> CodesFromAsync(string baseCode, CancellationToken cancellationToken);

    /// <summary>The lots for sale (Open or Reopened) with their raft and zone, read only, the latest harvest first. Null: of every zone.</summary>
    Task<IReadOnlyList<HarvestLot>> ListForSaleAsync(IReadOnlyCollection<Guid>? zoneIds, CancellationToken cancellationToken);

    /// <summary>The lots named on a sales invoice, whatever their status, with their raft and zone, tracked: the sale marks them changed or closes them (SALE-05).</summary>
    Task<IReadOnlyList<HarvestLot>> ListForInvoiceAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>
    /// Each lane of each lot with each seeding session of the lot's cycle on that lane, its seed lot and whether that seed lot is on a Completed receipt; a lane with no session has
    /// one row with no seed lot. What BR-TRACE-01 checks.
    /// </summary>
    Task<IReadOnlyList<LotLaneSeedLot>> LaneSeedLotsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>
    /// The lots of the yield report (BR-HARVEST-07) with their raft, zone and cycle, read only, as the columns the report reads: those harvested from <paramref name="from"/> to <paramref name="to"/> on rafts of the zones,
    /// or with <paramref name="wholeCycles"/> every lot of each cycle that has such a lot. Null zones: every zone.
    /// </summary>
    Task<IReadOnlyList<HarvestYieldLotRow>> ListForYieldAsync(IReadOnlyCollection<Guid>? zoneIds, DateOnly from, DateOnly to, bool wholeCycles, CancellationToken cancellationToken);

    /// <summary>How many lots are for sale now, of one zone or of every zone (BR-FARM-10).</summary>
    Task<int> CountForSaleAsync(Guid? zoneId, CancellationToken cancellationToken);

    /// <summary>The estimated kg of every lot of each cycle (all lots, not only a period); a cycle with no lot is left out.</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> KgByCycleAsync(IReadOnlyCollection<Guid> cycleIds, CancellationToken cancellationToken);

    /// <summary>The date of the last harvest lot of the cycle, or null when it has none (BR-CYCLE-06).</summary>
    Task<DateOnly?> LastHarvestDateAsync(Guid cycleId, CancellationToken cancellationToken);

    /// <summary>The lots still for sale whose days count from <paramref name="lastDay"/> or earlier: the day reopened, else the day weighed, else the harvest date (GFR-05).</summary>
    Task<int> CountForSaleSinceAtMostAsync(DateOnly lastDay, CancellationToken cancellationToken);

    /// <summary>The ids of the same lots, oldest first: what the daily close check looks at (GFR-05).</summary>
    Task<IReadOnlyList<Guid>> ListForSaleSinceAtMostAsync(DateOnly lastDay, CancellationToken cancellationToken);

    /// <summary>One page of the lots the filters match with their raft and zone, read only, in the order asked; the lot code breaks every tie, so a page never repeats or skips a lot.</summary>
    Task<IReadOnlyList<HarvestLotListRow>> SearchPageAsync(HarvestLotFilter filter, HarvestLotSort sort, bool descending, int skip, int take, CancellationToken cancellationToken);

    /// <summary>The count and the sums of every lot the filters match, in one query.</summary>
    Task<HarvestLotListSums> SumsAsync(HarvestLotFilter filter, CancellationToken cancellationToken);

    /// <summary>The product lines of these lots with their products, read only, in line order.</summary>
    Task<IReadOnlyList<HarvestLotProductLine>> ProductLinesOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>Adds the lot with the lanes and photos it holds.</summary>
    void Add(HarvestLot lot);

    /// <summary>Removes the lot with its lanes, photos, product lines, crew, weighing sheets and their cages: it is kept only in the audit log (BR-HARVEST-05).</summary>
    void Remove(HarvestLot lot);

    void AddLane(HarvestLotLane lane);

    void RemoveLane(HarvestLotLane lane);

    void AddPhoto(HarvestLotPhoto photo);

    void RemovePhoto(HarvestLotPhoto photo);

    void AddProductLine(HarvestLotProductLine line);

    void RemoveProductLine(HarvestLotProductLine line);

    /// <summary>Adds a sheet made for a lot that is already saved; the caller also adds it to <see cref="HarvestLot.Sheets"/>.</summary>
    void AddSheet(HarvestLotWeighingSheet sheet);

    /// <summary>Removes an empty sheet; the caller also takes it out of <see cref="HarvestLot.Sheets"/>.</summary>
    void RemoveSheet(HarvestLotWeighingSheet sheet);

    void AddCage(HarvestLotCage cage);

    void RemoveCage(HarvestLotCage cage);

    void AddTraderCage(HarvestLotTraderCage cage);

    void RemoveTraderCage(HarvestLotTraderCage cage);

    /// <summary>Adds a cage the trader reported weighed wrong; the caller also adds it to <see cref="HarvestLotWeighingSheet.CageDisputes"/>.</summary>
    void AddCageDispute(HarvestLotCageDispute dispute);

    /// <summary>The orders (not cancelled) each lot's harvest plan serves and their trader accounts; every id asked has an entry, empty for a lot outside a plan.</summary>
    Task<IReadOnlyDictionary<Guid, HarvestLotOrders>> OrdersOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>The lines of the invoices that stand (not Cancelled) that sell the kg of these sheets, read only.</summary>
    Task<IReadOnlyList<SheetInvoiceLine>> SheetInvoiceLinesAsync(IReadOnlyCollection<Guid> sheetIds, CancellationToken cancellationToken);

    /// <summary>
    /// The sheets that have an order, read only, each with its lot (raft and zone, product lines, harvest plan line), its cages, its reports and its order with the customer and the order lines: what the views of an
    /// order's sheets are worked out from. <paramref name="orderIds"/> keeps the sheets of these orders, <paramref name="planIds"/> those of lots recorded from a line of these harvest plans; null keeps all.
    /// </summary>
    Task<IReadOnlyList<HarvestLotWeighingSheet>> SheetsOfOrdersAsync(IReadOnlyCollection<Guid>? orderIds, IReadOnlyCollection<Guid>? planIds, CancellationToken cancellationToken);

    /// <summary>The weighing sheets of these lots with their cages, the order and its customer, read only.</summary>
    Task<IReadOnlyList<HarvestLotWeighingSheet>> SheetsOfLotsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);

    /// <summary>The ids among these sheets that have an invoice line on an invoice that stands (not Cancelled): nothing changes on them.</summary>
    Task<IReadOnlySet<Guid>> InvoicedSheetIdsAsync(IReadOnlyCollection<Guid> sheetIds, CancellationToken cancellationToken);

    /// <summary>
    /// The sheets made for this order, tracked, each with its lot, raft, cages, the trader's cages, the reports and its order with the customer: what taking the order off them changes. With <paramref name="planId"/>
    /// only the sheets of lots recorded from a line of that harvest plan.
    /// </summary>
    Task<IReadOnlyList<HarvestLotWeighingSheet>> SheetsOfOrderForEditAsync(Guid orderId, Guid? planId, CancellationToken cancellationToken);

    /// <summary>The order with its customer and its purchase request, tracked, for a sheet to be made for it; null when there is none.</summary>
    Task<SalesOrder?> FindOrderForSheetAsync(Guid orderId, CancellationToken cancellationToken);

    /// <summary>
    /// The sheets whose trader is this account (the customer of the sheet's order has it as its account), read only, each with its lot (and the lot's product lines), the cages of both sides, the reports and its order,
    /// the latest harvest first and then by sheet number.
    /// </summary>
    Task<IReadOnlyList<HarvestLotWeighingSheet>> ListSheetsOfTraderAsync(Guid traderAccountId, CancellationToken cancellationToken);

    /// <summary>The lots with what the stage of their weighing is worked out from: the product lines and the sheets with the cooperative's cages, the reports and the order's customer. Read only.</summary>
    Task<IReadOnlyList<HarvestLot>> ListForWeighingStageAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken);
}
