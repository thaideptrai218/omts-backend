using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>
/// The harvest plans (KHT): the Owner makes one for the rafts of any zones (the zone of a line is the zone of its raft), changes it, hands it to the Zone Managers of every zone of its lines, completes it once a Zone Manager handed it over, or
/// cancels it. A Draft is free to change; once it is handed over only the lines without a lot and without a lane left out can change, and lines can be added (the Zone Managers of a zone a change brings in are told).
/// A lane may wait in only one open plan at a time (MSG-PLAN-02). Lots and lanes left out move the plan along (<see cref="HarvestPlanProgress"/>). The service checks the zones of the lines; the API checks that the
/// role holds the right in some zone.
/// </summary>
public sealed class HarvestPlanService(
    IHarvestPlanRepository plans,
    IRaftRepository rafts,
    ICultivationCycleQuery cycleQuery,
    HarvestPlanAccess access,
    HarvestPlanCodeService codes,
    HarvestPlanViews views,
    HarvestPlanProgress progress,
    HarvestPlanNotifier notifier,
    WorkDayPlanHarvestLink workPlans,
    HarvestLotSheetService lotSheets,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string RecordType = nameof(HarvestPlan);

    private sealed record Prepared(IReadOnlyDictionary<Guid, Raft> Rafts, IReadOnlyList<SalesOrder> Orders, DateTimeOffset PlannedAt, IReadOnlyDictionary<Guid, Guid> CycleProducts);

    // ---- Creating ----

    public async Task<Result<HarvestPlanSaved>> CreateAsync(SaveHarvestPlanRequest request, CancellationToken cancellationToken)
    {
        var (entries, invalid) = HarvestPlanEntryReader.Read(request);
        if (entries is null)
        {
            return AppError.InvalidFields(invalid);
        }

        var prepared = await PrepareAsync(entries, stored: null, cancellationToken);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        if (!await access.MayWriteAsync(prepared.Value!.Rafts.Values.Select(r => r.ZoneId), PermissionAction.Create, cancellationToken))
        {
            return AppError.Forbidden;
        }

        // A typed code is checked before anything is spent; an empty one takes its number once the plan is valid.
        if (entries.Code is { } typed && await codes.DuplicateAsync(typed, null, cancellationToken) is { } taken)
        {
            return taken;
        }

        var (code, codeError) = await codes.ForNewAsync(entries.Code, cancellationToken);
        if (codeError is not null)
        {
            return codeError;
        }

        var ready = prepared.Value!;
        var me = currentUser.AccountId!.Value;
        var plan = new HarvestPlan
        {
            Code = code!,
            PlannedAt = ready.PlannedAt,
            PlannedDate = BusinessClock.ToBusinessDate(ready.PlannedAt),
            Note = entries.Note,
            CreatedByAccountId = me,
        };
        foreach (var entry in entries.Lines)
        {
            plan.Lines.Add(NewLine(plan, entry, ready.Rafts[entry.RaftId], (ready.CycleProducts.TryGetValue(entry.RaftId, out var product) ? product : (Guid?)null)));
        }

        foreach (var order in ready.Orders)
        {
            plan.Orders.Add(new SalesOrderHarvestPlan { OrderId = order.Id, PlanId = plan.Id });
        }

        // Each line has the work-day plan of the people who harvest it.
        await workPlans.EnsurePlansAsync(plan, StaffingByLine(entries), cancellationToken);
        plans.Add(plan);
        audit.Record(new AuditEntry("HarvestPlan.Created", RecordType) { RecordId = plan.Id, RecordCode = plan.Code, After = Snapshot(plan, ready.Orders.ToDictionary(o => o.Id, o => o.Code)) });
        if (await SaveAsync(plan, cancellationToken) is { } error)
        {
            return error;
        }

        return await SavedAsync(plan.Id, cancellationToken);
    }

    // ---- Changing ----

    /// <summary>
    /// Replaces the header, the orders and the lines of a plan that is not over. Once confirmed, a line with its lot or a lane left out must come back unchanged (MSG-PLAN-03). An order may be added to a plan that has lots; one
    /// is taken off only while none of its sheets on the plan's lots is invoiced (409 <see cref="HarvestLotSheetService.PlanOrderInvoicedReason"/>), and its other sheets there become free stock.
    /// </summary>
    /// <param name="extraCages">The cages an order joining the plan adds, by line (<see cref="HarvestPlanJoinService"/>): what the notice says, also for a line with no expected cages.</param>
    // The work-day plans of the lines move with the plan, which saves twice when a person's first assignment of a day changes hands: all in one transaction.
    public Task<Result<HarvestPlanSaved>> UpdateAsync(Guid planId, SaveHarvestPlanRequest request, CancellationToken cancellationToken, IReadOnlyDictionary<Guid, decimal>? extraCages = null) =>
        unitOfWork.ExecuteInTransactionAsync(() => UpdateCoreAsync(planId, request, extraCages, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<HarvestPlanSaved>> UpdateCoreAsync(Guid planId, SaveHarvestPlanRequest request, IReadOnlyDictionary<Guid, decimal>? extraCages, CancellationToken cancellationToken)
    {
        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null || !await access.MayReadAsync(plan, cancellationToken))
        {
            return AppError.NotFound;
        }

        if (!HarvestPlanRules.AllowsEdit(plan.StatusId))
        {
            return WrongStatus(plan);
        }

        var zonesBefore = HarvestPlanAccess.ZoneIdsOf(plan);
        if (!await access.MayWriteAsync(zonesBefore, PermissionAction.Edit, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var (entries, invalid) = HarvestPlanEntryReader.Read(request);
        if (entries is null)
        {
            return AppError.InvalidFields(invalid);
        }

        var isDraft = plan.StatusId == StatusIds.HarvestPlan.Draft;

        if (entries.Lines.Any(l => l.Id is { } id && plan.Lines.All(s => s.Id != id)))
        {
            return AppError.InvalidFields(["Lines"]);
        }

        var prepared = await PrepareAsync(entries, plan, cancellationToken);
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        var ready = prepared.Value!;
        if (!await access.MayWriteAsync(ready.Rafts.Values.Select(r => r.ZoneId), PermissionAction.Edit, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (!isDraft && await CheckHandedOverEditAsync(plan, entries, ready, cancellationToken) is { } refused)
        {
            return refused;
        }

        // An order cannot leave the plan while one of its sheets on the plan's lots is invoiced; otherwise its sheets there lose it (free stock), as when the order is cancelled.
        var keptOrderIds = ready.Orders.Select(o => o.Id).ToHashSet();
        var removedOrderIds = plan.Orders.Select(o => o.OrderId).Where(id => !keptOrderIds.Contains(id)).ToList();
        if (removedOrderIds.Count > 0 && await lotSheets.PlanOrderRefusalAsync(plan.Id, removedOrderIds, cancellationToken) is { } orderInvoiced)
        {
            return orderInvoiced;
        }

        var (code, codeError) = await codes.ForEditAsync(entries.Code, plan.Id, plan.Code, cancellationToken);
        if (codeError is not null)
        {
            return codeError;
        }

        var orderCodes = plan.Orders.Where(o => o.Order is not null).ToDictionary(o => o.OrderId, o => o.Order.Code);
        foreach (var order in ready.Orders)
        {
            orderCodes[order.Id] = order.Code;
        }

        // The people of the work-day plan of each line go with it: to the new day, and off a line that is taken out or moved to another raft. Checked before the plan changes.
        var newDate = BusinessClock.ToBusinessDate(ready.PlannedAt);
        var keptLines = plan.Lines.Where(l => entries.Lines.Any(e => e.Id == l.Id)).ToDictionary(l => l.Id, l => ready.Rafts[entries.Lines.First(e => e.Id == l.Id).RaftId]);
        if (await workPlans.FollowAsync(plan, ready.PlannedAt, newDate, keptLines, cancellationToken) is { } workPlanRefused)
        {
            return workPlanRefused;
        }

        var before = Snapshot(plan, orderCodes);
        var cagesBefore = plan.Lines.ToDictionary(l => l.Id, l => l.ExpectedCageCount);
        var ordersAdded = ready.Orders.Where(o => plan.Orders.All(link => link.OrderId != o.Id)).Select(o => o.Code).Order(StringComparer.Ordinal).ToList();
        var allDoneBefore = HarvestPlanProgress.AllDone(plan);
        plan.Code = code;
        plan.PlannedAt = ready.PlannedAt;
        plan.PlannedDate = newDate;
        plan.Note = entries.Note;
        ApplyOrders(plan, ready.Orders);
        if (removedOrderIds.Count > 0)
        {
            await lotSheets.DetachPlanOrdersAsync(plan.Id, removedOrderIds, plan.Code, cancellationToken);
        }

        ApplyLines(plan, entries, ready);
        await workPlans.EnsurePlansAsync(plan, StaffingByLine(entries), cancellationToken);
        unitOfWork.MarkChanged(plan);
        if (!isDraft)
        {
            // Lines taken out or added can finish the plan, or leave one open; a zone a line was added in is told, as the plan was handed over before it was there.
            progress.Settle(plan, allDoneBefore);
            var brought = HarvestPlanAccess.ZoneIdsOf(plan).Except(zonesBefore).ToList();
            if (brought.Count > 0)
            {
                await notifier.AssignedAsync(plan, brought, currentUser.AccountId!.Value, cancellationToken);
            }

            // The people already out harvesting are told of what they now have to bring in.
            var more = ExtraWork(plan, cagesBefore, ordersAdded, extraCages, brought);
            if (more.Count > 0)
            {
                await notifier.ExtraWorkAsync(plan, ordersAdded, more, currentUser.AccountId!.Value, cancellationToken);
            }
        }

        var (changedBefore, changedAfter) = AuditDiff.Changed(before, Snapshot(plan, orderCodes));
        if (changedAfter is not null)
        {
            audit.Record(new AuditEntry("HarvestPlan.Updated", RecordType) { RecordId = plan.Id, RecordCode = plan.Code, Before = changedBefore, After = changedAfter });
        }

        if (await SaveAsync(plan, cancellationToken) is { } error)
        {
            return error;
        }

        return await SavedAsync(plan.Id, cancellationToken);
    }

    /// <summary>
    /// "Chốt kế hoạch": the Draft is confirmed and handed to the Zone Managers of its zone, who are told, and the crews are locked with it: every work-day plan of its lines that is Staffing or Ready is locked in the same
    /// transaction (<see cref="WorkDayPlanHarvestLink.LockForConfirmAsync"/>); a plan short of people answers 409 CONFIRM_SHORT unless <c>confirmShort</c>. Every raft needs an Open cycle, and no lane may wait in another open plan.
    /// A purchase request behind an order of the plan must be accepted first (<see cref="HarvestLotRequestGuard.EnsureAcceptedForConfirm"/>); an order added after the confirmation is not checked here, its weighing still is.
    /// </summary>
    public async Task<Result<HarvestPlanSaved>> ConfirmAsync(Guid planId, HarvestPlanActionRequest request, CancellationToken cancellationToken)
    {
        var locked = new List<OMTS.Domain.Entities.Labor.WorkDayPlan>();
        var result = await unitOfWork.ExecuteInTransactionAsync(() => ConfirmCoreAsync(planId, request, locked, cancellationToken), saved => saved.IsSuccess, cancellationToken);
        if (result.IsSuccess)
        {
            // After the commit, so a message is never queued for a confirmation that did not stay.
            foreach (var crew in locked)
            {
                workPlans.QueueWorkOrder(crew);
            }
        }

        return result;
    }

    private async Task<Result<HarvestPlanSaved>> ConfirmCoreAsync(Guid planId, HarvestPlanActionRequest request, List<OMTS.Domain.Entities.Labor.WorkDayPlan> locked, CancellationToken cancellationToken)
    {
        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null || !await access.MayReadAsync(plan, cancellationToken))
        {
            return AppError.NotFound;
        }

        if (!await access.MayWriteAsync(HarvestPlanAccess.ZoneIdsOf(plan), PermissionAction.Edit, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (!HarvestPlanRules.AllowsConfirm(plan.StatusId))
        {
            return WrongStatus(plan);
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (plan.Lines.Count == 0)
        {
            return AppError.InvalidFields(["Lines"]);
        }

        // The requests behind the orders are accepted before the plan starts; checked before any crew is locked.
        if (HarvestLotRequestGuard.EnsureAcceptedForConfirm(plan.Orders.Select(o => o.Order)) is { } unaccepted)
        {
            return unaccepted;
        }

        foreach (var line in plan.Lines.OrderBy(l => l.LineNumber))
        {
            if (await RaftRefusalAsync(line.Raft, cancellationToken) is { } refused)
            {
                return refused;
            }
        }

        var wanted = plan.Lines.GroupBy(l => l.RaftId).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.SelectMany(l => l.Lanes).Select(l => l.LaneId).ToHashSet());
        if (await ClashAsync(wanted, plan.Id, cancellationToken) is { } clash)
        {
            return clash;
        }

        // Confirming locks the crews of the lines (one transaction with the confirmation): a raft short of people is asked about first.
        await workPlans.EnsurePlansAsync(plan, new Dictionary<int, HarvestLineStaffing>(), cancellationToken);
        var (crews, lockError) = await workPlans.LockForConfirmAsync(plan, request.ConfirmShort, cancellationToken);
        if (lockError is not null)
        {
            return lockError;
        }

        locked.AddRange(crews);
        var shortWarnings = WorkDayPlanHarvestLink.ShortWarnings(plan);

        var me = currentUser.AccountId!.Value;
        plan.AssignedAt = timeProvider.GetUtcNow();
        plan.AssignedByAccountId = me;
        progress.Move(plan, StatusIds.HarvestPlan.Assigned);
        audit.Record(new AuditEntry("HarvestPlan.Confirmed", RecordType) { RecordId = plan.Id, RecordCode = plan.Code });
        await notifier.AssignedAsync(plan, HarvestPlanAccess.ZoneIdsOf(plan), me, cancellationToken);

        if (await SaveAsync(plan, cancellationToken) is { } error)
        {
            return error;
        }

        var handedOut = await SavedAsync(plan.Id, cancellationToken);
        return handedOut.IsSuccess && shortWarnings.Count > 0 ? handedOut.Value! with { Warnings = shortWarnings } : handedOut;
    }

    /// <summary>The Owner's manual "Hoàn thành" is gone: a plan completes by itself when every line is done. 409 HARVEST_PLAN_AUTOMATIC, nothing changed.</summary>
    public Task<Result<HarvestPlanSaved>> FinishAsync(Guid planId, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<HarvestPlanSaved>>(HarvestPlanHandoverService.Finish());

    /// <summary>Cancels a plan that is not over and has no lot (Draft, Đã chốt, or Đang thu with only lanes left out), with a reason (MSG-PLAN-04 once a lot exists).</summary>
    public Task<Result<HarvestPlanSaved>> CancelAsync(Guid planId, CancelHarvestPlanRequest request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => CancelCoreAsync(planId, request, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<HarvestPlanSaved>> CancelCoreAsync(Guid planId, CancelHarvestPlanRequest request, CancellationToken cancellationToken)
    {
        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null || !await access.MayReadAsync(plan, cancellationToken))
        {
            return AppError.NotFound;
        }

        if (!await access.MayWriteAsync(HarvestPlanAccess.ZoneIdsOf(plan), PermissionAction.Delete, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (!HarvestPlanRules.AllowsCancel(plan.StatusId))
        {
            return WrongStatus(plan);
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > HarvestPlanRules.MaxNoteLength)
        {
            return AppError.Invalid("Reason");
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (plan.Lines.Any(l => l.Lot is not null))
        {
            return AppError.Conflict(UserMessages.PlanCannotBeCancelled(plan.Code));
        }

        await workPlans.CancelAsync(plan, reason, cancellationToken);

        plan.CancelledAt = timeProvider.GetUtcNow();
        plan.CancelledByAccountId = currentUser.AccountId;
        plan.CancelReason = reason;
        var from = plan.StatusId;
        plan.StatusId = StatusIds.HarvestPlan.Cancelled;
        unitOfWork.MarkChanged(plan);
        audit.RecordStatusChange(RecordType, plan.Id, plan.Code, from, plan.StatusId, reason);
        if (await SaveAsync(plan, cancellationToken) is { } error)
        {
            return error;
        }

        return await SavedAsync(plan.Id, cancellationToken);
    }

    // ---- Checking ----

    /// <summary>
    /// What the entries name, checked against the database: the rafts (of any zone) and their lanes and the orders, then the lanes against the other open plans (MSG-PLAN-02). The rafts come tracked, with their zone and lanes;
    /// the product of each raft is that of its Open cycle.
    /// </summary>
    private async Task<Result<Prepared>> PrepareAsync(HarvestPlanEntries entries, HarvestPlan? stored, CancellationToken cancellationToken)
    {
        // A plan is made for sales orders (MSG-PLAN-07): one plan may serve many orders, but never none.
        if (entries.SalesOrderIds.Count == 0)
        {
            return AppError.Conflict(UserMessages.PlanNeedsSalesOrder(), new Dictionary<string, object?> { ["field"] = "SalesOrderIds" });
        }

        var invalid = new List<string>();
        var now = timeProvider.GetUtcNow();
        var plannedAt = entries.PlannedAt.ToOffset(BusinessClock.UtcOffset);

        var keptRafts = stored?.Lines.Select(l => l.RaftId).ToHashSet() ?? [];
        var keptLanes = stored?.Lines.SelectMany(l => l.Lanes).Select(l => l.LaneId).ToHashSet() ?? [];
        var raftById = new Dictionary<Guid, Raft>();
        foreach (var raftId in entries.Lines.Select(l => l.RaftId).Distinct())
        {
            if (await rafts.GetForEditAsync(raftId, cancellationToken) is { } raft)
            {
                raftById[raftId] = raft;
            }
        }

        var usedLanes = new HashSet<(Guid, Guid)>();
        foreach (var entry in entries.Lines)
        {
            var field = $"Line {entry.LineNumber}";
            // A raft (and its zone) that left use since stays on a plan that already has it.
            if (!raftById.TryGetValue(entry.RaftId, out var raft)
                || ((raft.StatusId != StatusIds.Usage.InUse || raft.Zone.StatusId != StatusIds.Usage.InUse) && !keptRafts.Contains(raft.Id)))
            {
                invalid.Add($"{field} raft");
                continue;
            }

            // Lanes are optional: a line without them is checked for its raft only (old plans keep the lanes they have).
            var lanes = raft.Lanes.Where(l => entry.LaneNumbers.Contains(l.LaneNumber) && (l.StatusId == StatusIds.Lane.InUse || keptLanes.Contains(l.Id))).ToList();
            if (entry.LaneNumbers.Count > 0 && (lanes.Count != entry.LaneNumbers.Count || lanes.Any(l => !usedLanes.Add((raft.Id, l.Id)))))
            {
                invalid.Add($"{field} lanes");
            }

            // The person in charge is an Owner or a Zone Manager of the raft's zone.
            if (entry.ResponsibleAccountId is { } inCharge && await workPlans.InChargeOfHarvestAsync(raft.ZoneId, inCharge, cancellationToken) is null)
            {
                invalid.Add($"{field} responsible");
            }
        }

        var linked = stored?.Orders.Select(o => o.OrderId).ToHashSet() ?? [];
        var orders = await plans.OrdersByIdsAsync(entries.SalesOrderIds, cancellationToken);
        if (orders.Count != entries.SalesOrderIds.Count
            || orders.Any(o => !linked.Contains(o.Id) && o.StatusId is not (StatusIds.SalesOrder.Draft or StatusIds.SalesOrder.Delivering)))
        {
            invalid.Add("Sales orders");
        }

        // One order has at most one active plan (MSG-PLAN-08); a plan may serve many orders. A cancelled plan frees its orders.
        if (invalid.Count == 0 && orders.Count > 0)
        {
            var existing = await plans.PlansOfOrdersAsync(orders.Select(o => o.Id).ToList(), cancellationToken);
            var taken = existing.FirstOrDefault(p => p.StatusId != StatusIds.HarvestPlan.Cancelled && p.PlanId != stored?.Id);
            if (taken is not null)
            {
                var orderCode = orders.First(o => o.Id == taken.OrderId).Code;
                return AppError.Conflict(UserMessages.PlanOrderAlreadyPlanned(orderCode, taken.PlanCode), new Dictionary<string, object?> { ["field"] = "SalesOrderIds" });
            }
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid.Distinct().ToList());
        }

        var wanted = entries.Lines.GroupBy(l => l.RaftId).ToDictionary(
            g => g.Key, g => (IReadOnlySet<Guid>)g.SelectMany(l => raftById[l.RaftId].Lanes.Where(lane => l.LaneNumbers.Contains(lane.LaneNumber)).Select(lane => lane.Id)).ToHashSet());
        if (await ClashAsync(wanted, stored?.Id, cancellationToken) is { } clash)
        {
            return clash;
        }

        return new Prepared(raftById, orders, plannedAt, await plans.CycleProductsAsync(raftById.Keys.ToList(), cancellationToken));
    }

    /// <summary>MSG-PLAN-02 when a lane wanted by this plan already waits in another open plan.</summary>
    private async Task<AppError?> ClashAsync(IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> wanted, Guid? exceptPlanId, CancellationToken cancellationToken)
    {
        var claims = await plans.OpenLaneClaimsAsync(wanted.Keys.ToList(), exceptPlanId, cancellationToken);
        var clash = HarvestPlanRules.Clashes(claims.Select(c => (c.RaftId, c.LaneId, c.PlanCode)), wanted).FirstOrDefault();
        if (clash is null)
        {
            return null;
        }

        var inClash = claims.Where(c => c.RaftId == clash.RaftId && c.PlanCode == clash.OtherPlanCode && clash.LaneIds.Contains(c.LaneId)).ToList();
        return AppError.Conflict(
            UserMessages.PlanLanesInAnotherPlan(inClash[0].RaftCode, inClash.Select(c => c.LaneNumber).Order().ToList(), clash.OtherPlanCode),
            new Dictionary<string, object?> { ["field"] = "Lines" });
    }

    /// <summary>The raft of a line can be harvested: In Use in a zone In Use, with an Open cycle.</summary>
    private async Task<AppError?> RaftRefusalAsync(Raft raft, CancellationToken cancellationToken)
    {
        if (raft.StatusId != StatusIds.Usage.InUse)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Raft {raft.Code}", statusCatalog.DisplayNameOf(raft.StatusId)));
        }

        if (raft.Zone.StatusId != StatusIds.Usage.InUse)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Farming zone {raft.Zone.Code}", statusCatalog.DisplayNameOf(raft.Zone.StatusId)));
        }

        return await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken) is null
            ? AppError.Conflict(UserMessages.WrongStatus($"Raft {raft.Code}", "without an Open cycle"))
            : null;
    }

    /// <summary>
    /// A plan handed to the Zone Managers: a line with its lot or a lane left out must come back as it is (MSG-PLAN-03), every other line is free, and a line that is new or moved to another raft needs an Open cycle.
    /// </summary>
    private async Task<AppError?> CheckHandedOverEditAsync(HarvestPlan plan, HarvestPlanEntries entries, Prepared ready, CancellationToken cancellationToken)
    {
        foreach (var line in plan.Lines.Where(l => HarvestPlanRules.LineLocked(HarvestPlanRules.FactsOf(l))))
        {
            var entry = entries.Lines.FirstOrDefault(e => e.Id == line.Id);
            // A form without lanes (a line is a raft) leaves the lanes of the line as they are.
            var sameLanes = entry is not null && (entry.LaneNumbers.Count == 0 || entry.LaneNumbers.SequenceEqual(line.Lanes.Select(l => l.Lane.LaneNumber).Order()));
            if (entry is null || entry.RaftId != line.RaftId || !sameLanes || entry.ExpectedCageCount != line.ExpectedCageCount || entry.Note != line.Note)
            {
                return AppError.Conflict(UserMessages.PlanLineAlreadyHarvested(plan.Code, line.Raft.Code), new Dictionary<string, object?> { ["lineId"] = line.Id });
            }
        }

        foreach (var entry in entries.Lines)
        {
            var stored = entry.Id is { } id ? plan.Lines.FirstOrDefault(l => l.Id == id) : null;
            if (stored is null || stored.RaftId != entry.RaftId)
            {
                if (await RaftRefusalAsync(ready.Rafts[entry.RaftId], cancellationToken) is { } refused)
                {
                    return refused;
                }
            }
        }

        return null;
    }

    // ---- Applying ----

    private static HarvestPlanLine NewLine(HarvestPlan plan, HarvestPlanLineEntries entry, Raft raft, Guid? cycleProductId)
    {
        var line = new HarvestPlanLine
        {
            PlanId = plan.Id,
            LineNumber = entry.LineNumber,
            RaftId = raft.Id,
            Raft = raft,
            ExpectedProductId = cycleProductId,
            ExpectedCageCount = entry.ExpectedCageCount,
            Note = entry.Note,
        };
        foreach (var lane in raft.Lanes.Where(l => entry.LaneNumbers.Contains(l.LaneNumber)))
        {
            line.Lanes.Add(new HarvestPlanLane { LineId = line.Id, LaneId = lane.Id, Lane = lane });
        }

        return line;
    }

    private void ApplyOrders(HarvestPlan plan, IReadOnlyList<SalesOrder> wanted)
    {
        var wantedIds = wanted.Select(o => o.Id).ToHashSet();
        foreach (var link in plan.Orders.Where(o => !wantedIds.Contains(o.OrderId)).ToList())
        {
            plan.Orders.Remove(link);
            plans.RemoveOrderLink(link);
        }

        var have = plan.Orders.Select(o => o.OrderId).ToHashSet();
        foreach (var order in wanted.Where(o => !have.Contains(o.Id)))
        {
            var link = new SalesOrderHarvestPlan { OrderId = order.Id, PlanId = plan.Id };
            plan.Orders.Add(link);
            plans.AddOrderLink(link);
        }
    }

    /// <summary>Lines are matched by id: a kept line takes the new fields and lanes, a line not sent is taken out (it has no lot and no lane left out, or the check before refused), a line with no id is new. Lines are numbered as sent.</summary>
    private void ApplyLines(HarvestPlan plan, HarvestPlanEntries entries, Prepared ready)
    {
        var unused = plan.Lines.ToList();
        foreach (var entry in entries.Lines)
        {
            var raft = ready.Rafts[entry.RaftId];
            var line = entry.Id is { } id ? unused.FirstOrDefault(l => l.Id == id) : null;
            if (line is null)
            {
                var added = NewLine(plan, entry, raft, (ready.CycleProducts.TryGetValue(raft.Id, out var addedProduct) ? addedProduct : (Guid?)null));
                plan.Lines.Add(added);
                plans.AddLine(added);
                foreach (var lane in added.Lanes)
                {
                    plans.AddLane(lane);
                }

                continue;
            }

            unused.Remove(line);
            line.LineNumber = entry.LineNumber;
            // The product follows the raft's cycle; a line of the same raft keeps the one it has when the cycle names none (a cycle started before products were recorded), another raft starts with the one of its own cycle.
            line.ExpectedProductId = ready.CycleProducts.TryGetValue(raft.Id, out var cycleProduct) ? cycleProduct : line.RaftId == raft.Id ? line.ExpectedProductId : null;
            line.ExpectedCageCount = entry.ExpectedCageCount;
            line.Note = entry.Note;
            var sameRaft = line.RaftId == raft.Id;
            // No lanes sent: a line of the same raft keeps the lanes it has; a line moved to another raft has none.
            var wantedLanes = entry.LaneNumbers.Count == 0 && sameRaft
                ? line.Lanes.Select(l => l.Lane).ToList()
                : raft.Lanes.Where(l => entry.LaneNumbers.Contains(l.LaneNumber)).ToList();
            foreach (var lane in line.Lanes.Where(l => !sameRaft || wantedLanes.All(w => w.Id != l.LaneId)).ToList())
            {
                line.Lanes.Remove(lane);
                plans.RemoveLane(lane);
            }

            line.RaftId = raft.Id;
            line.Raft = raft;
            foreach (var lane in wantedLanes.Where(w => line.Lanes.All(l => l.LaneId != w.Id)))
            {
                var row = new HarvestPlanLane { LineId = line.Id, LaneId = lane.Id, Lane = lane };
                line.Lanes.Add(row);
                plans.AddLane(row);
            }
        }

        foreach (var removed in unused)
        {
            foreach (var lane in removed.Lanes.ToList())
            {
                removed.Lanes.Remove(lane);
                plans.RemoveLane(lane);
            }

            plan.Lines.Remove(removed);
            plans.RemoveLine(removed);
        }
    }

    /// <summary>
    /// The lines still to harvest that got more work: a new line, more expected cages (or a first number), or cages an order joining added. When an order was added with no such line, every line still to harvest. Empty when
    /// nothing was added. The zones a change newly brought in are left out: their people are told the whole plan.
    /// </summary>
    private static IReadOnlyList<ExtraHarvestWork> ExtraWork(
        HarvestPlan plan, IReadOnlyDictionary<Guid, decimal?> cagesBefore, IReadOnlyList<string> ordersAdded, IReadOnlyDictionary<Guid, decimal>? extraCages, IReadOnlyCollection<Guid> broughtZoneIds)
    {
        var open = plan.Lines.Where(l => !HarvestPlanRules.LineDone(HarvestPlanRules.FactsOf(l)) && !broughtZoneIds.Contains(l.Raft.ZoneId)).OrderBy(l => l.LineNumber).ToList();
        var more = new List<ExtraHarvestWork>();
        foreach (var line in open)
        {
            var isNew = !cagesBefore.TryGetValue(line.Id, out var was);
            decimal? extra = extraCages is not null && extraCages.TryGetValue(line.Id, out var joined) ? joined
                : isNew ? line.ExpectedCageCount
                : line.ExpectedCageCount > (was ?? line.ExpectedCageCount) ? line.ExpectedCageCount - was
                : null;
            if (isNew || extra is not null || (was is null && line.ExpectedCageCount is not null))
            {
                more.Add(new ExtraHarvestWork(line, extra));
            }
        }

        return more.Count > 0 || ordersAdded.Count == 0 ? more : [.. open.Select(l => new ExtraHarvestWork(l, null))];
    }

    // ---- Saving ----

    /// <summary>The one save of a plan. The loser of two parallel saves with one code answers MSG-GEN-02.</summary>
    private async Task<AppError?> SaveAsync(HarvestPlan plan, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DuplicateRecordException)
        {
            var code = plan.Code;
            var id = plan.Id;
            unitOfWork.DiscardChanges();
            return await codes.DuplicateAsync(code, id, cancellationToken) is { } duplicate
                ? duplicate
                : AppError.Conflict(UserMessages.AlreadyExists(HarvestPlanCodeService.ObjectName));
        }
    }

    private async Task<Result<HarvestPlanSaved>> SavedAsync(Guid planId, CancellationToken cancellationToken)
    {
        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null)
        {
            return AppError.NotFound;
        }

        var saved = UserMessages.Saved($"{HarvestPlanCodeService.ObjectName} {plan.Code}");
        return new HarvestPlanSaved(await views.ViewAsync(plan, cancellationToken), saved.Text, saved.Code);
    }

    /// <summary>The people each line needs and its person in charge as sent, by line number; a line that sends none keeps (or starts with) its own.</summary>
    private static IReadOnlyDictionary<int, HarvestLineStaffing> StaffingByLine(HarvestPlanEntries entries) =>
        entries.Lines.ToDictionary(l => l.LineNumber, l => new HarvestLineStaffing(l.RequiredPeople, l.ResponsibleAccountId));

    private static object Snapshot(HarvestPlan plan, IReadOnlyDictionary<Guid, string> orderCodes) => new
    {
        plan.Code,
        plan.PlannedAt,
        plan.Note,
        Orders = plan.Orders.Select(o => orderCodes.GetValueOrDefault(o.OrderId) ?? o.OrderId.ToString()).Order().ToList(),
        Lines = plan.Lines.OrderBy(l => l.LineNumber).Select(l => new
        {
            l.LineNumber,
            RaftCode = l.Raft?.Code,
            Lanes = l.Lanes.Select(x => x.Lane?.LaneNumber ?? 0).Order().ToList(),
            l.ExpectedProductId,
            l.ExpectedCageCount,
            l.Note,
        }).ToList(),
    };

    private AppError WrongStatus(HarvestPlan plan) =>
        AppError.Conflict(UserMessages.WrongStatus($"{HarvestPlanCodeService.ObjectName} {plan.Code}", statusCatalog.DisplayNameOf(plan.StatusId)));
}
