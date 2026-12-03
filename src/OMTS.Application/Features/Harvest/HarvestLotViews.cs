using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Interfaces.Storage;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Cultivation.Cycles;
using OMTS.Application.Features.Traceability.Publishing;
using OMTS.Domain.Constants;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Common;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>The lot answers, with signed photo links, the figures of the sales port and the commands the caller has. Every caller has already passed the zone check on the record.</summary>
public sealed class HarvestLotViews(
    IHarvestLotSalesQuery sales,
    IHarvestPlanRepository harvestPlans,
    HarvestLotReferenceReader referenceReader,
    IProductRepository products,
    ProvenanceReadiness readiness,
    IAccountRepository accounts,
    IWorkDayPlanRepository workPlans,
    RecordCrewAttendance crewAttendance,
    IFileStorage storage,
    IStatusCatalog statusCatalog,
    PermissionService permissions,
    ICurrentUser currentUser)
{
    /// <summary>BR-HARVEST-05: the Cooperative Owner corrects or removes any lot, a Zone Manager of the zone only a lot they recorded. Whether the cycle still allows it is asked apart.</summary>
    public static bool MayCorrect(AccountAccess? access, HarvestLot lot, Guid zoneId) =>
        access is not null
        && access.Allows(PermissionFunctions.Harvests, PermissionAction.Edit, PermissionScope.ZoneScoped, zoneId)
        && (access.IsCooperativeOwner || lot.RecordedByAccountId == access.AccountId);

    /// <summary>HARVEST-02: a lot for sale, closed by a Zone Manager of the zone (whoever recorded it) or the Cooperative Owner, whatever the state of its cycle (BR-HARVEST-04).</summary>
    public static bool MayClose(AccountAccess? access, HarvestLot lot, Guid zoneId) =>
        lot.IsForSale && access is not null && access.Allows(PermissionFunctions.HarvestLots, PermissionAction.Edit, PermissionScope.ZoneScoped, zoneId);

    /// <summary>The weighing and the manual reopen: a Zone Manager of the zone or the Cooperative Owner, whoever recorded the lot (HarvestLots Edit).</summary>
    private static bool MayManage(AccountAccess? access, Guid zoneId) =>
        access is not null && access.Allows(PermissionFunctions.HarvestLots, PermissionAction.Edit, PermissionScope.ZoneScoped, zoneId);

    /// <summary>A lot waiting for its weighing, or for sale, can be weighed (again) by the Cooperative Owner alone: a Zone Manager sees no weighing sheet (owner decision of 03/12/2026).</summary>
    public static bool MayWeigh(AccountAccess? access, HarvestLot lot, Guid zoneId) =>
        lot.StatusId is StatusIds.HarvestLot.AwaitingWeighing or StatusIds.HarvestLot.Open or StatusIds.HarvestLot.Reopened && access?.IsCooperativeOwner == true && MayManage(access, zoneId);

    /// <summary>A Closed lot not closed by an invoice can be reopened by hand by <see cref="MayManage"/>.</summary>
    public static bool MayReopen(AccountAccess? access, HarvestLot lot, Guid zoneId) => HarvestLotStatusService.MayReopenByHand(lot) && MayManage(access, zoneId);

    public async Task<AccountAccess?> AccessAsync(CancellationToken cancellationToken) =>
        currentUser.AccountId is { } accountId ? await permissions.GetAccessAsync(accountId, cancellationToken) : null;

    /// <summary>One lot with its lanes, photos and cycle; the raft comes with its zone.</summary>
    public async Task<HarvestLotView> ViewAsync(HarvestLot lot, Raft raft, CancellationToken cancellationToken)
    {
        var named = lot.WeighedByAccountId is { } weigher ? new[] { lot.RecordedByAccountId, weigher } : [lot.RecordedByAccountId];
        var names = await accounts.GetDisplayNamesAsync(named, cancellationToken);
        var figures = await sales.FiguresAsync([lot.Id], cancellationToken);
        var access = await AccessAsync(cancellationToken);
        var canCorrect = CanEdit(lot.Cycle, raft) && MayCorrect(access, lot, raft.ZoneId);
        var canRemove = canCorrect && !await sales.IsOnAnyInvoiceAsync(lot.Id, cancellationToken);
        var missing = (await readiness.MissingAsync([lot.Id], cancellationToken))[lot.Id];
        var onCurrentInvoice = (await sales.LotsOnCurrentInvoiceAsync([lot.Id], cancellationToken)).Contains(lot.Id);
        var photos = new List<HarvestLotPhotoView>(lot.Photos.Count);
        foreach (var photo in lot.Photos.OrderBy(p => p.SortOrder))
        {
            photos.Add(new HarvestLotPhotoView(photo.FileKey, photo.SortOrder, await storage.GetReadUrlAsync(photo.FileKey, cancellationToken: cancellationToken), photo.Id));
        }

        var catalogue = await ProductsOfAsync([lot], cancellationToken);
        var plan = (await harvestPlans.PlansOfLotsAsync([lot.Id], cancellationToken)).FirstOrDefault();
        return new HarvestLotView(
            lot.Id,
            lot.LotCode,
            lot.CycleId,
            raft.Id,
            raft.Code,
            raft.ZoneId,
            raft.Zone.Code,
            lot.HarvestedAt,
            lot.HarvestDate,
            LaneNumbers(lot),
            FinishedLaneNumbers(lot),
            lot.CageCount,
            lot.KgPerCage,
            lot.EstimatedKg,
            HarvestLotFigures.Shown(lot, figures[lot.Id]),
            lot.StatusId,
            statusCatalog.DisplayNameOf(lot.StatusId),
            lot.ReopenedOn,
            lot.CloseDate,
            lot.LeftoverKg,
            lot.CloseReason,
            lot.OriginState,
            lot.PublishedAt,
            lot.WithdrawnAt,
            missing,
            LotPublishRules.Block(access, lot, raft.ZoneId, onCurrentInvoice) is null,
            photos,
            lot.RecordedByAccountId,
            names.GetValueOrDefault(lot.RecordedByAccountId),
            canCorrect,
            canRemove,
            MayClose(access, lot, raft.ZoneId),
            RowVersionGuard.Encode(lot.RowVersion),
            ProductLines(lot, catalogue),
            plan is null ? null : new HarvestLotPlanRef(plan.PlanId, plan.PlanCode),
            lot.OverPlanReason,
            await crewAttendance.ViewAsync(lot.Crew, lot.HarvestDate, cancellationToken),
            lot.Lanes.OrderBy(l => l.Lane.LaneNumber).Select(l => new HarvestLanePercentView(l.Lane.LaneNumber, l.HarvestedPercent)).ToList(),
            lot.WeighedKg,
            lot.WeighedAt,
            lot.WeighedByAccountId is { } by ? names.GetValueOrDefault(by) : null,
            MayWeigh(access, lot, raft.ZoneId),
            MayReopen(access, lot, raft.ZoneId),
            await referenceReader.ReferencesAsync(lot, plan, cancellationToken),
            await referenceReader.ProductBalancesAsync(lot, catalogue, cancellationToken));
    }

    /// <summary>The harvest plan (KHT) each lot was recorded from; a lot outside a plan is absent.</summary>
    private async Task<IReadOnlyDictionary<Guid, HarvestLotPlanRef>> PlansOfAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken cancellationToken) =>
        (await harvestPlans.PlansOfLotsAsync(lotIds, cancellationToken)).ToDictionary(p => p.LotId, p => new HarvestLotPlanRef(p.PlanId, p.PlanCode));

    /// <summary>The products named by the lines of the lots, read from the catalogue: a line saved in this request names its product by id only.</summary>
    private async Task<IReadOnlyDictionary<Guid, Domain.Entities.Sales.Product>> ProductsOfAsync(IEnumerable<HarvestLot> lots, CancellationToken cancellationToken)
    {
        var ids = lots.SelectMany(l => l.ProductLines).Select(l => l.ProductId).Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<Guid, Domain.Entities.Sales.Product>() : (await products.GetByIdsAsync(ids, cancellationToken)).ToDictionary(p => p.Id);
    }

    /// <summary>The products of the lot in line order, with their codes; empty for a lot recorded before products.</summary>
    private static List<HarvestLotProductLineView> ProductLines(HarvestLot lot, IReadOnlyDictionary<Guid, Domain.Entities.Sales.Product> catalogue) =>
        lot.ProductLines.OrderBy(l => l.LineNumber).Select(l =>
        {
            var product = l.Product ?? catalogue.GetValueOrDefault(l.ProductId);
            return new HarvestLotProductLineView(l.ProductId, product?.Code ?? string.Empty, product?.Name ?? string.Empty, l.CageCount, l.Kg, l.WeighedKg);
        }).ToList();

    /// <summary>The lots of one cycle with their lanes: lots for sale first, then the latest harvest first (SCR-HARVEST-01). The raft comes with its zone.</summary>
    public async Task<IReadOnlyList<HarvestLotListItem>> ListAsync(IReadOnlyList<HarvestLot> lots, CultivationCycle cycle, Raft raft, CancellationToken cancellationToken)
    {
        var ids = lots.Select(l => l.Id).ToList();
        var figures = await sales.FiguresAsync(ids, cancellationToken);
        var onInvoice = await sales.LotsOnAnyInvoiceAsync(ids, cancellationToken);
        var onCurrentInvoice = await sales.LotsOnCurrentInvoiceAsync(ids, cancellationToken);
        var missing = await readiness.MissingAsync(ids, cancellationToken);
        var editable = CanEdit(cycle, raft);
        var access = await AccessAsync(cancellationToken);
        var catalogue = await ProductsOfAsync(lots, cancellationToken);
        var planOf = await PlansOfAsync(ids, cancellationToken);
        var workPlanOf = await workPlans.PlansOfHarvestLotsAsync(ids, cancellationToken);
        var crews = await crewAttendance.ViewsAsync(lots.Select(l => (l.Id, (IEnumerable<IRecordEmployee>)l.Crew, l.HarvestDate)), cancellationToken);
        return lots
            .OrderByDescending(l => l.IsForSale).ThenByDescending(l => l.HarvestedAt)
            .Select(lot =>
            {
                var worked = HarvestLotFigures.Shown(lot, figures[lot.Id]);
                var canCorrect = editable && MayCorrect(access, lot, raft.ZoneId);
                return new HarvestLotListItem(
                    lot.Id, lot.LotCode, lot.HarvestedAt, lot.HarvestDate, LaneNumbers(lot), FinishedLaneNumbers(lot), lot.CageCount, lot.KgPerCage, lot.EstimatedKg,
                    worked.InvoicedKg, worked.RemainingKg, lot.StatusId, statusCatalog.DisplayNameOf(lot.StatusId), lot.OriginState,
                    missing[lot.Id], LotPublishRules.Block(access, lot, raft.ZoneId, onCurrentInvoice.Contains(lot.Id)) is null,
                    canCorrect, canCorrect && !onInvoice.Contains(lot.Id), MayClose(access, lot, raft.ZoneId), RowVersionGuard.Encode(lot.RowVersion), ProductLines(lot, catalogue), planOf.GetValueOrDefault(lot.Id),
                    crews[lot.Id], workPlanOf.GetValueOrDefault(lot.Id)?.Id, workPlanOf.GetValueOrDefault(lot.Id)?.Code);
            })
            .ToList();
    }

    /// <summary>BR-HARVEST-05, as the writes answer it: an Open cycle, with neither the raft nor the zone Discontinued.</summary>
    private static bool CanEdit(CultivationCycle cycle, Raft raft) => CultivationCycleViews.CanEdit(cycle, raft, raft.Zone.StatusId == StatusIds.Usage.InUse);

    private static List<int> LaneNumbers(HarvestLot lot) => lot.Lanes.Select(l => l.Lane.LaneNumber).Order().ToList();

    private static List<int> FinishedLaneNumbers(HarvestLot lot) => lot.Lanes.Where(l => l.IsFinished).Select(l => l.Lane.LaneNumber).Order().ToList();
}
