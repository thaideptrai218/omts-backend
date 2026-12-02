using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.WaterQuality.Dtos;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>
/// Builds the answers: one plan with its lines, lanes, orders and buttons, and the rows of the list. The plan comes with its lines (raft and zone, lanes, product, lot) and orders. A Zone Manager gets only the lines of
/// its own zones, so the zones, the progress and the buttons are those of what it sees.
/// </summary>
public sealed class HarvestPlanViews(
    IAccountRepository accounts, IStatusCatalog statusCatalog, HarvestPlanAccess access, IHarvestPlanRepository planRepository, HarvestPlanCageTargets targets, ICurrentUser currentUser)
{
    /// <param name="harvestZones">When given (the harvest screen), only the lines of these zones, among those the caller sees.</param>
    public async Task<HarvestPlanView> ViewAsync(HarvestPlan plan, CancellationToken cancellationToken, IReadOnlySet<Guid>? harvestZones = null) =>
        (await ViewManyAsync([plan], cancellationToken, harvestZones))[0];

    /// <summary>
    /// The views of several plans, each as <see cref="ViewAsync"/> gives it, with the caller's scope, the names of the people and the maturity of the rafts read once for all of them.
    /// </summary>
    public async Task<IReadOnlyList<HarvestPlanView>> ViewManyAsync(IReadOnlyList<HarvestPlan> plans, CancellationToken cancellationToken, IReadOnlySet<Guid>? harvestZones = null)
    {
        var scope = await access.ScopeAsync(PermissionAction.View, cancellationToken);
        var visibleOf = plans.ToDictionary(p => p.Id, p => HarvestPlanAccess.VisibleLines(p, scope).Where(l => harvestZones is null || harvestZones.Contains(l.Raft.ZoneId)).ToList());
        var ids = plans.SelectMany(p => new[] { p.CreatedByAccountId, HarvestPlanRules.InChargeOf(p), p.AssignedByAccountId, p.CancelledByAccountId }.OfType<Guid>()
                .Concat(visibleOf[p.Id].SelectMany(l => l.Lanes).Select(l => l.SkippedByAccountId).OfType<Guid>()))
            .Distinct().ToList();
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : await accounts.GetDisplayNamesAsync(ids, cancellationToken);

        // The day each raft is mature, for the screen to warn (never refuse) before an early harvest; only lines still open need it.
        var openRaftIds = plans.SelectMany(p => visibleOf[p.Id].Where(l => l.Lot is null).Select(l => l.RaftId)).Distinct().ToList();
        IReadOnlyDictionary<Guid, CycleMaturity> maturity = openRaftIds.Count == 0 ? new Dictionary<Guid, CycleMaturity>() : await planRepository.CycleMaturityAsync(openRaftIds, cancellationToken);

        var ordered = await targets.OfAsync(plans, cancellationToken);
        var views = new List<HarvestPlanView>(plans.Count);
        foreach (var plan in plans)
        {
            views.Add(await ViewOfAsync(plan, visibleOf[plan.Id], names, maturity, ordered.TryGetValue(plan.Id, out var cages) ? cages : null, cancellationToken));
        }

        return views;
    }

    private async Task<HarvestPlanView> ViewOfAsync(
        HarvestPlan plan, IReadOnlyList<HarvestPlanLine> visible, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, CycleMaturity> maturity, decimal? orderedCages, CancellationToken cancellationToken)
    {
        var caller = await access.CallerAsync(HarvestPlanAccess.ZoneIdsOf(plan), cancellationToken);
        AccountRef? Ref(Guid? id) => id is { } value ? new AccountRef(value, names.GetValueOrDefault(value) ?? string.Empty) : null;

        var inProgress = HarvestPlanRules.AllowsHarvest(plan.StatusId);
        var mayHarvest = new Dictionary<Guid, bool>();
        foreach (var zoneId in visible.Select(l => l.Raft.ZoneId).Distinct())
        {
            mayHarvest[zoneId] = await access.MayHarvestAsync(zoneId, cancellationToken);
        }

        var lineViews = new List<HarvestPlanLineView>();
        var canHarvestNow = false;
        foreach (var line in visible.OrderBy(l => l.LineNumber))
        {
            var fact = HarvestPlanRules.FactsOf(line);
            var inLot = line.Lot?.Lanes.Select(l => l.LaneId).ToHashSet() ?? [];
            var lanes = line.Lanes.OrderBy(l => l.Lane.LaneNumber).Select(l => new HarvestPlanLaneView(
                l.LaneId, l.Lane.LaneNumber, HarvestPlanRules.LaneState(inLot.Contains(l.LaneId), l.IsSkipped), inLot.Contains(l.LaneId) ? line.Lot?.LotCode : null,
                l.SkippedAt, Ref(l.SkippedByAccountId), l.SkipReason)).ToList();
            // A lot is recorded from a line when the plan is confirmed or being harvested and the work-day plan of the line is open: a plan short of people never blocks the record.
            var canHarvest = inProgress && !HarvestPlanRules.LineDone(fact) && mayHarvest[line.Raft.ZoneId]
                && (line.WorkDayPlan is null || WorkDayPlanRules.Open(line.WorkDayPlan.Status));
            canHarvestNow |= canHarvest;
            lineViews.Add(new HarvestPlanLineView(
                line.Id, line.LineNumber, line.RaftId, line.Raft.Code, ZoneView(line.Raft.Zone),
                line.ExpectedProduct is { } p ? new HarvestPlanProductView(p.Id, p.Code, p.Name, p.SizeMinCm, p.SizeMaxCm) : null, line.ExpectedCageCount, line.Note,
                HarvestPlanRules.LineState(fact),
                line.Lot is { } lot ? new HarvestPlanLotView(lot.Id, lot.LotCode, lot.CageCount, lot.EstimatedKg, lot.HarvestedAt, lot.WeighedKg) : null,
                lanes, canHarvest, HarvestPlanRules.LineLocked(fact),
                line.Lot is null && maturity.TryGetValue(line.RaftId, out var cycle) ? cycle.ExpectedHarvestDate : null,
                WorkPlanOf(line), line.IsClosed));
        }

        var hasLot = plan.Lines.Any(l => l.Lot is not null);
        var harvestedCages = HarvestPlanCageTargets.Harvested(plan);
        var canFinish = HarvestPlanRules.IsInCharge(plan, currentUser.AccountId) && HarvestPlanRules.EnoughCages(orderedCages, harvestedCages);
        return new HarvestPlanView(
            plan.Id, plan.Code, plan.StatusId, statusCatalog.DisplayNameOf(plan.StatusId), plan.Executor, ZonesOf(visible), plan.PlannedAt, plan.Note,
            Ref(plan.CreatedByAccountId), plan.AssignedAt, Ref(plan.AssignedByAccountId), plan.CompletedAt, plan.CancelledAt, Ref(plan.CancelledByAccountId), plan.CancelReason,
            lineViews, OrderViews(plan), Progress(visible),
            HarvestPlanRules.AllowedActions(plan.StatusId, caller, hasLot, canHarvestNow, canFinish),
            plan.CreatedAt, RowVersionGuard.Encode(plan.RowVersion), StaffingOf(plan), Ref(HarvestPlanRules.InChargeOf(plan)), orderedCages, harvestedCages);
    }

    public async Task<IReadOnlyList<HarvestPlanListItem>> ListItemsAsync(IReadOnlyList<HarvestPlan> plans, CancellationToken cancellationToken)
    {
        var ids = plans.Select(p => p.CreatedByAccountId).Distinct().ToList();
        var names = ids.Count == 0 ? new Dictionary<Guid, string>() : await accounts.GetDisplayNamesAsync(ids, cancellationToken);
        var scope = await access.ScopeAsync(PermissionAction.View, cancellationToken);
        return plans.Select(p =>
        {
            var visible = HarvestPlanAccess.VisibleLines(p, scope);
            return new HarvestPlanListItem(
                p.Id, p.Code, p.StatusId, statusCatalog.DisplayNameOf(p.StatusId), p.Executor, ZonesOf(visible), p.PlannedAt, p.Note,
                visible.OrderBy(l => l.LineNumber).Select(l => l.Raft.Code).Distinct().ToList(), OrderViews(p), Progress(visible),
                names.GetValueOrDefault(p.CreatedByAccountId), RowVersionGuard.Encode(p.RowVersion),
                visible.Any(l => l.ExpectedCageCount is not null) ? visible.Sum(l => l.ExpectedCageCount ?? 0m) : null,
                StaffingOf(p));
        }).ToList();
    }

    private static HarvestLineWorkPlanView? WorkPlanOf(HarvestPlanLine line) => line.WorkDayPlan is { } w
        ? new HarvestLineWorkPlanView(w.Id, w.Code, w.Status, w.RequiredPeople, WorkDayPlanRules.Present(w), WorkDayPlanRules.Missing(w), WorkDayPlanRules.IsFull(w),
            w.ResponsibleAccount is { } who ? new AccountRef(who.Id, who.DisplayName) : null)
        : null;

    /// <summary>
    /// The people of a plan: the sum over the work-day plans of its lines (the people needed, confirmed, invited, declined and hired outside; ready when every plan is staffed). A plan whose lines have no work-day plan yet
    /// (made before them) has no people and no number needed.
    /// </summary>
    private static HarvestPlanStaffingSummary StaffingOf(HarvestPlan plan)
    {
        var works = plan.Lines.Select(l => l.WorkDayPlan).OfType<WorkDayPlan>().Where(w => w.Status != WorkDayPlanStatus.Cancelled).ToList();
        if (works.Count == 0)
        {
            return new HarvestPlanStaffingSummary(null, 0, 0, 0, 0, 0, true);
        }

        var confirmed = works.Sum(w => w.Members.Count(m => m.IsConfirmed));
        return new HarvestPlanStaffingSummary(
            works.Sum(w => w.RequiredPeople),
            confirmed,
            works.Sum(w => w.Members.Count(m => m.State == WorkDayMemberState.Invited)),
            works.Sum(w => w.Members.Count(m => m.State == WorkDayMemberState.Declined)),
            works.Sum(w => w.OutsiderHires.Sum(h => h.People)),
            works.Sum(WorkDayPlanRules.Missing),
            works.All(w => WorkDayPlanRules.IsStaffed(w.Status)));
    }

    public HarvestPlanOrderView OrderView(SalesOrder order) => new(
        order.Id, order.Code, order.StatusId, statusCatalog.DisplayNameOf(order.StatusId),
        order.Customer is { } c ? new HarvestPlanCustomerView(c.Id, c.Code, c.Name) : null);

    private static HarvestPlanZoneView ZoneView(Domain.Entities.Farming.FarmingZone zone) => new(zone.Id, zone.Code, zone.Name);

    /// <summary>The distinct zones of the lines, by zone code.</summary>
    private static IReadOnlyList<HarvestPlanZoneView> ZonesOf(IEnumerable<HarvestPlanLine> lines) =>
        lines.Select(l => l.Raft.Zone).DistinctBy(z => z.Id).OrderBy(z => z.Code).Select(ZoneView).ToList();

    private IReadOnlyList<HarvestPlanOrderView> OrderViews(HarvestPlan plan) =>
        plan.Orders.Select(o => o.Order).OrderBy(o => o.Code).Select(OrderView).ToList();

    private static HarvestPlanProgressView Progress(IReadOnlyCollection<HarvestPlanLine> lines)
    {
        var facts = lines.Select(HarvestPlanRules.FactsOf).ToList();
        var lanesHarvested = lines.Where(l => l.Lot is not null).Sum(l => l.Lanes.Count(lane => l.Lot!.Lanes.Any(x => x.LaneId == lane.LaneId)));
        return new HarvestPlanProgressView(facts.Count, facts.Count(HarvestPlanRules.LineDone), facts.Sum(f => f.LaneCount), lanesHarvested, facts.Sum(f => f.SkippedCount));
    }
}
