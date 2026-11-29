using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Interfaces.Storage;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Cultivation.Cycles;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Purchasing;

namespace OMTS.Application.Features.Cultivation.Seeding;

/// <summary>The lanes In Use and how many have seed (BR-CYCLE-02); the source of MSG-CYCLE-01 and MSG-CYCLE-02.</summary>
public sealed record SeedingFigures(int LaneCount, int SeededCount, IReadOnlyList<int> NotSeededLanes);

/// <summary>The session answers, with the commands the caller has. Every caller has already passed the zone check on the record.</summary>
public sealed class SeedingViews(
    IAccountRepository accounts,
    IWorkDayPlanRepository workPlans,
    INurseryBatchRepository nurseries,
    Workforce.RecordCrewAttendance crewAttendance,
    PermissionService permissions,
    ICurrentUser currentUser,
    IFileStorage storage)
{
    /// <summary>BR-CYCLE-02: the Cooperative Owner corrects any session, a Zone Manager of the zone only one they recorded. Whether the cycle still allows it is asked apart.</summary>
    public static bool MayCorrect(AccountAccess? access, SeedingRecord record, Guid zoneId) =>
        access is not null
        && access.Allows(PermissionFunctions.CultivationCycles, PermissionAction.Edit, PermissionScope.ZoneScoped, zoneId)
        && (access.IsCooperativeOwner || record.RecordedByAccountId == access.AccountId);

    public static SeedingFigures Figures(Raft raft, IReadOnlyDictionary<Guid, LaneState> states)
    {
        // A lane put out of service is no longer one of the lanes to seed (decision of 12/11/2026).
        var inUse = raft.Lanes.Where(l => l.StatusId == StatusIds.Lane.InUse && !l.IsOutOfService).OrderBy(l => l.LaneNumber).ToList();
        var notSeeded = inUse.Where(l => states[l.Id] == LaneState.NotSeeded).Select(l => l.LaneNumber).ToList();
        return new SeedingFigures(inUse.Count, inUse.Count - notSeeded.Count, notSeeded);
    }

    public static SeedLotRef LotRef(PurchaseReceiptLine lot) => new(
        lot.Id, SeedingValues.LotCode(lot), lot.ReceiptId, lot.Receipt.Code, lot.Receipt.ReceiptDate, lot.ItemId, lot.Item?.Code, lot.Item?.Name, lot.Item?.Unit ?? lot.Unit, lot.Receipt.SupplierId, lot.Receipt.Supplier.Name);

    public async Task<AccountAccess?> AccessAsync(CancellationToken cancellationToken) =>
        currentUser.AccountId is { } accountId ? await permissions.GetAccessAsync(accountId, cancellationToken) : null;

    /// <summary>One session, with its lanes, cycle, raft, zone and seed lot.</summary>
    /// <param name="states">The lanes of the raft today.</param>
    public async Task<SeedingRecordView> ViewAsync(SeedingRecord record, IReadOnlyDictionary<Guid, LaneState> states, CancellationToken cancellationToken)
    {
        var names = await accounts.GetDisplayNamesAsync([record.RecordedByAccountId], cancellationToken);
        var planCodes = await PlanCodesAsync([record], cancellationToken);
        var batchCodes = await BatchCodesAsync([record], cancellationToken);
        return await ViewOneAsync(record, record.Cycle, names.GetValueOrDefault(record.RecordedByAccountId), await AccessAsync(cancellationToken), states, planCodes, batchCodes, cancellationToken);
    }

    /// <summary>The sessions of the cycle, which comes with its raft and zone, as they were read.</summary>
    public async Task<IReadOnlyList<SeedingRecordView>> ListAsync(
        IReadOnlyList<SeedingRecord> records, CultivationCycle cycle, IReadOnlyDictionary<Guid, LaneState> states, CancellationToken cancellationToken)
    {
        var names = await accounts.GetDisplayNamesAsync(records.Select(r => r.RecordedByAccountId).Distinct().ToList(), cancellationToken);
        var access = await AccessAsync(cancellationToken);
        var planCodes = await PlanCodesAsync(records, cancellationToken);
        var batchCodes = await BatchCodesAsync(records, cancellationToken);
        var views = new List<SeedingRecordView>(records.Count);
        foreach (var record in records)
        {
            views.Add(await ViewOneAsync(record, cycle, names.GetValueOrDefault(record.RecordedByAccountId), access, states, planCodes, batchCodes, cancellationToken));
        }

        return views;
    }

    /// <summary>The codes of the work-day plans the sessions were recorded from, in one query.</summary>
    private Task<IReadOnlyDictionary<Guid, string>> PlanCodesAsync(IEnumerable<SeedingRecord> records, CancellationToken cancellationToken) =>
        workPlans.CodesAsync(records.Select(r => r.WorkDayPlanId).OfType<Guid>().ToList(), cancellationToken);

    /// <summary>The codes of the nursery batches the sessions took their seed from, in one query.</summary>
    private Task<IReadOnlyDictionary<Guid, string>> BatchCodesAsync(IEnumerable<SeedingRecord> records, CancellationToken cancellationToken) =>
        nurseries.CodesAsync(records.Select(r => r.NurseryBatchId).OfType<Guid>().ToList(), cancellationToken);

    private async Task<SeedingRecordView> ViewOneAsync(
        SeedingRecord record, CultivationCycle cycle, string? recordedBy, AccountAccess? access, IReadOnlyDictionary<Guid, LaneState> states, IReadOnlyDictionary<Guid, string> planCodes,
        IReadOnlyDictionary<Guid, string> batchCodes, CancellationToken cancellationToken)
    {
        var raft = cycle.Raft;
        var inALot = record.Lanes.Any(l => states.TryGetValue(l.LaneId, out var state) && SeedingLaneRules.IsInAHarvestLot(state));
        var photos = new List<SeedingPhotoView>(record.Photos.Count);
        foreach (var photo in record.Photos.OrderBy(p => p.SortOrder))
        {
            photos.Add(new SeedingPhotoView(photo.Id, photo.SortOrder, await storage.GetReadUrlAsync(photo.FileKey, cancellationToken: cancellationToken)));
        }

        return new SeedingRecordView(
            record.Id,
            cycle.Id,
            raft.Id,
            raft.Code,
            record.SeedingDate,
            LotRef(record.SeedLotLine),
            record.Quantity,
            record.Lanes.Select(l => l.Lane.LaneNumber).Order().ToList(),
            record.RecordedByAccountId,
            recordedBy,
            record.CreatedAt,
            CultivationCycleViews.CanEdit(cycle, raft, raft.Zone.StatusId == StatusIds.Usage.InUse) && !inALot && MayCorrect(access, record, raft.ZoneId),
            RowVersionGuard.Encode(record.RowVersion),
            record.IssueId,
            record.Issue?.Code,
            record.OverPlanReason,
            photos,
            record.Lanes.OrderBy(l => l.Lane.LaneNumber).Select(l => new SeedingLanePercentView(l.Lane.LaneNumber, l.SeededPercent)).ToList(),
            await crewAttendance.ViewAsync(record.Crew, record.SeedingDate, cancellationToken),
            record.ResponsibleAccountId,
            record.ResponsibleAccountId is { } responsible ? (await accounts.GetDisplayNamesAsync([responsible], cancellationToken)).GetValueOrDefault(responsible) : null,
            record.WorkDayPlanId,
            record.WorkDayPlanId is { } planId ? planCodes.GetValueOrDefault(planId) : null,
            record.NurseryBatchId,
            record.NurseryBatchId is { } batchId ? batchCodes.GetValueOrDefault(batchId) : null);
    }

    /// <summary>MSG-GEN-05 "Seeding session saved.", and the offer to mark the seeding complete when no lane is left Not seeded (CYCLE-02.0 step 7).</summary>
    public async Task<SeedingRecordSaved> SavedAsync(SeedingRecord record, Raft raft, LaneStateReader laneStates, DateOnly today, CancellationToken cancellationToken)
    {
        var states = (await laneStates.ReadAsync(raft, today, cancellationToken)).States;
        var saved = UserMessages.Saved("Seeding session");
        return new SeedingRecordSaved(
            await ViewAsync(record, states, cancellationToken),
            record.Cycle.SeedingCompletedOn is null && Figures(raft, states).NotSeededLanes.Count == 0,
            RowVersionGuard.Encode(record.Cycle.RowVersion),
            saved.Text,
            saved.Code);
    }
}

