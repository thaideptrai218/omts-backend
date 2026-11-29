using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Cultivation.Nursery;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Cultivation.Seeding;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>What decides whether a session can be recorded on a raft (the rules of <see cref="SeedingRecordService"/>), read for the plan of the raft.</summary>
/// <param name="OpenCycle">The raft has an Open cycle. Without one a cycle must be started from a ready nursery batch of the zone before the first session.</param>
/// <param name="FromNursery">The open cycle draws from a nursery batch (its pool is the seed lot).</param>
/// <param name="SeedingCompleted">The seeding of the open cycle is marked complete.</param>
/// <param name="PoolRemaining">Pieces left in the pool of the batch of the open cycle.</param>
/// <param name="ZoneHasNurserySeed">A Completed nursery batch of the zone has pieces left to start a cycle from.</param>
/// <param name="HasStockedLot">A seed lot bought has stock on hand (the old way, for an open cycle that draws from no nursery batch).</param>
/// <param name="SeedableLanes">Lanes the next session can choose (<see cref="SeedingLaneRules.SeedableNumbers"/>).</param>
internal sealed record SeedingRaftFacts(bool OpenCycle, bool FromNursery, bool SeedingCompleted, decimal PoolRemaining, bool ZoneHasNurserySeed, bool HasStockedLot, int SeedableLanes);

/// <summary>What decides whether a nursery batch can be the source of a Seeding plan: its zone and status, the pieces its pool still holds and what the other open Seeding plans already expect from it.</summary>
internal readonly record struct SourceBatchFacts(Guid ZoneId, int StatusId, decimal PiecesLeft, decimal Reserved);

/// <summary>
/// Whether a Seeding plan can be made for a raft: the same rules the seeding session uses, so no plan is made for a place where the session would be refused. 409 with the reason code <c>NO_SEED_LOT</c> (no seed lot in
/// stock: a ready nursery batch of the zone with pieces left, the pool of the batch of the cycle, or for an old-way cycle a lot with stock) or <c>NO_FREE_LANE</c> (no lane of the raft can take a session now).
/// </summary>
public sealed class WorkDayPlanSeedingChecks(
    IRaftRepository rafts,
    ICultivationCycleQuery cycleQuery,
    ICultivationCycleRepository cycles,
    INurseryBatchRepository nurseries,
    ISeedLotRepository lots,
    IWorkDayPlanRepository plans,
    LaneStateReader laneStates,
    TimeProvider timeProvider)
{
    public const string NoSeedLot = "NO_SEED_LOT";
    public const string NoFreeLane = "NO_FREE_LANE";

    /// <summary>The source batch is in another zone than the raft of the plan.</summary>
    public const string BatchOtherZone = "BATCH_OTHER_ZONE";

    /// <summary>The source batch is not ready: it is still Nursing or was cancelled.</summary>
    public const string BatchNotReady = "BATCH_NOT_READY";

    /// <summary>The source batch has no pieces left (used up or closed).</summary>
    public const string BatchEmpty = "BATCH_EMPTY";

    /// <summary>The expected quantity is not above 0, or is more than the batch has left after the other open Seeding plans.</summary>
    public const string BatchShort = "BATCH_SHORT";

    /// <summary>The raft has an open cycle that draws from another nursery batch than the plan's source batch.</summary>
    public const string BatchOtherCycle = "BATCH_OTHER_CYCLE";

    public const string SourceBatchField = "Source nursery batch";
    public const string ExpectedQuantityField = "Expected quantity";

    /// <summary>The verdict for one raft: null when a session can be recorded, else the reason code and the sentence.</summary>
    internal static (string Code, string Text)? Verdict(string raftCode, SeedingRaftFacts facts)
    {
        var noLot = (NoSeedLot, $"Bè {raftCode} chưa có lô giống để thả: cần một đợt ươm đã xong còn giống trong vùng.");
        if (facts.OpenCycle)
        {
            if (facts.FromNursery)
            {
                if (facts.SeedingCompleted)
                {
                    return (NoFreeLane, $"Bè {raftCode} đã hoàn tất thả giống nên không ghi nhận thêm lần thả.");
                }

                if (facts.PoolRemaining <= 0)
                {
                    return (NoSeedLot, $"Đợt ươm của bè {raftCode} đã hết giống để thả.");
                }
            }
            else if (!facts.HasStockedLot)
            {
                return noLot;
            }
        }
        else if (!facts.ZoneHasNurserySeed)
        {
            return noLot;
        }

        return facts.SeedableLanes == 0 ? (NoFreeLane, $"Bè {raftCode} không còn làn nào để thả giống.") : null;
    }

    /// <summary>The verdict for a source batch and the quantity the plan expects from it: null when the plan may take it, else the reason code and the sentence. The checks run in the order of the codes.</summary>
    internal static (string Code, string Text)? BatchVerdict(Guid planZoneId, string batchCode, SourceBatchFacts facts, decimal quantity)
    {
        if (facts.ZoneId != planZoneId)
        {
            return (BatchOtherZone, $"Đợt ươm {batchCode} không thuộc khu vực của bè này.");
        }

        if (facts.StatusId == StatusIds.NurseryBatch.Closed)
        {
            return (BatchEmpty, $"Đợt ươm {batchCode} đã đóng, phần giống còn lại đã được ghi giảm.");
        }

        if (facts.StatusId != StatusIds.NurseryBatch.Completed)
        {
            return (BatchNotReady, $"Đợt ươm {batchCode} chưa ươm xong nên chưa thể lấy giống để thả.");
        }

        if (facts.PiecesLeft <= 0)
        {
            return (BatchEmpty, $"Đợt ươm {batchCode} đã hết giống để thả.");
        }

        if (quantity <= 0)
        {
            return (BatchShort, "Số lượng dự kiến phải lớn hơn 0.");
        }

        var available = Math.Max(0m, facts.PiecesLeft - facts.Reserved);
        return quantity > available
            ? (BatchShort, $"Đợt ươm {batchCode} còn {facts.PiecesLeft:0.###} mảnh, đã dành {facts.Reserved:0.###} mảnh cho các kế hoạch thả giống khác nên chỉ còn {available:0.###} mảnh; không thể dự kiến {quantity:0.###} mảnh.")
            : null;
    }

    /// <summary>
    /// A raft with an open cycle takes seed only from the batch that cycle draws from; a raft with no open cycle takes any available batch of the zone. Null when the plan's batch fits, else the reason code and the sentence.
    /// </summary>
    internal static (string Code, string Text)? CycleBatchVerdict(string raftCode, bool openCycle, Guid? cycleBatchId, string? cycleBatchCode, Guid planBatchId, string planBatchCode)
    {
        if (!openCycle || cycleBatchId == planBatchId)
        {
            return null;
        }

        return (BatchOtherCycle, cycleBatchId is null
            ? $"Bè {raftCode} đang nuôi không từ đợt ươm nào nên không nhận giống từ đợt ươm {planBatchCode}."
            : $"Bè {raftCode} đang nuôi từ đợt ươm {cycleBatchCode}, không phải {planBatchCode}.");
    }

    /// <summary>409 BATCH_OTHER_CYCLE when the open cycle of the raft draws from another batch than <paramref name="batch"/>, else null.</summary>
    public async Task<AppError?> CycleBatchRefusalAsync(Raft raft, NurseryBatch batch, CancellationToken cancellationToken)
    {
        var open = await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken);
        if (open is null)
        {
            return null;
        }

        var cycle = await cycles.GetAsync(open.Id, cancellationToken);
        var cycleBatchId = cycle?.NurseryBatchId;
        var cycleBatch = cycleBatchId is { } id && id != batch.Id ? await nurseries.GetAsync(id, cancellationToken) : null;
        return CycleBatchVerdict(raft.Code, cycle is not null, cycleBatchId, cycleBatch?.Code, batch.Id, batch.Code) is { } refused
            ? WorkDayPlanStaffingService.Refused(refused.Text, refused.Code)
            : null;
    }

    /// <summary>
    /// The source batch of a Seeding plan in the zone, checked with <see cref="BatchVerdict"/>: 400 on <c>Source nursery batch</c> when no such batch exists, else 409 with BATCH_OTHER_ZONE, BATCH_NOT_READY, BATCH_EMPTY or
    /// BATCH_SHORT. <paramref name="exceptPlanId"/> is the plan being changed: what it already reserves is not counted. The batch comes back tracked, for the plan to point at.
    /// </summary>
    public async Task<(NurseryBatch? Batch, AppError? Error)> SourceBatchAsync(Guid zoneId, Guid batchId, decimal quantity, Guid? exceptPlanId, CancellationToken cancellationToken)
    {
        var batch = await nurseries.GetForEditAsync(batchId, cancellationToken);
        if (batch is null)
        {
            return (null, AppError.Invalid(SourceBatchField));
        }

        var seeded = (await nurseries.SeededByBatchAsync([batch.Id], null, cancellationToken)).GetValueOrDefault(batch.Id);
        var reserved = (await plans.ReservedByBatchAsync([batch.Id], exceptPlanId, cancellationToken)).GetValueOrDefault(batch.Id);
        var facts = new SourceBatchFacts(batch.ZoneId, batch.StatusId, NurseryRules.PoolRemaining(batch, seeded) ?? 0m, reserved);
        return BatchVerdict(zoneId, batch.Code, facts, quantity) is { } refused
            ? (null, WorkDayPlanStaffingService.Refused(refused.Text, refused.Code))
            : (batch, null);
    }

    /// <summary>The rafts In Use of the zone with whether each can be seeded, whether the zone has seed to hang at all, and the ready nursery batches with seed left. Lanes are read as of the day (never later than today); <paramref name="exceptPlanId"/> is the plan being edited.</summary>
    public async Task<WorkDayPlanSeedingOptions> OptionsAsync(Guid zoneId, DateOnly? date, Guid? exceptPlanId, CancellationToken cancellationToken)
    {
        var today = timeProvider.Today();
        var day = date is { } d && d < today ? d : today;
        var inUse = (await rafts.ListByZoneAsync(zoneId, StatusIds.Usage.InUse, cancellationToken)).ToList();
        var days = inUse.Count == 0 ? new Dictionary<Guid, LaneDay>() : (await laneStates.ReadManyAsync(inUse, day, cancellationToken)).ToDictionary(p => p.Key, p => p.Value);

        var ready = await nurseries.CompletedAsync(zoneId, null, cancellationToken);
        var seeded = await nurseries.SeededByBatchAsync(ready.Select(b => b.Id).ToList(), null, cancellationToken);
        var nurserySeed = ready.Any(b => NurseryRules.Remaining(b.Survivors ?? 0m, seeded.GetValueOrDefault(b.Id)) > 0);

        var facts = new List<(Raft Raft, SeedingRaftFacts Facts, Guid? CycleBatchId, string? CycleBatchCode)>();
        bool? stocked = null;
        foreach (var raft in inUse)
        {
            var open = await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken);
            var cycle = open is null ? null : await cycles.GetAsync(open.Id, cancellationToken);
            var completed = cycle?.SeedingCompletedOn is not null;
            var fromNursery = cycle?.NurseryBatchId is not null;
            var pool = 0m;
            string? cycleBatchCode = null;
            if (cycle?.NurseryBatchId is { } batchId)
            {
                var batch = await nurseries.GetForPoolAsync(batchId, cancellationToken);
                cycleBatchCode = batch?.Code;
                pool = batch is null ? 0m : NurseryRules.PoolRemaining(batch, (await nurseries.SeededByBatchAsync([batch.Id], null, cancellationToken)).GetValueOrDefault(batch.Id)) ?? 0m;
            }

            if (cycle is not null && !fromNursery)
            {
                stocked ??= (await lots.ListOfferedAsync(Guid.Empty, cancellationToken)).Any(l => l.QuantityReceived - l.QuantityReturned - l.QuantityConsumed > 0);
            }

            var lanes = days.TryGetValue(raft.Id, out var laneDay) ? SeedingLaneRules.SeedableNumbers(raft, laneDay, completed).Count : 0;
            facts.Add((raft, new SeedingRaftFacts(cycle is not null, fromNursery, completed, pool, nurserySeed, stocked == true, lanes), cycle?.NurseryBatchId, cycleBatchCode));
        }

        var options = facts.Select(f =>
        {
            var verdict = Verdict(f.Raft.Code, f.Facts);
            return new WorkDayPlanSeedingRaft(f.Raft.Id, f.Raft.Code, verdict is null, verdict?.Code, verdict?.Text, f.CycleBatchId, f.CycleBatchCode);
        }).ToList();
        var withSeed = ready.Where(b => NurseryRules.Remaining(b.Survivors ?? 0m, seeded.GetValueOrDefault(b.Id)) > 0).ToList();
        var reserved = await plans.ReservedByBatchAsync(withSeed.Select(b => b.Id).ToList(), exceptPlanId, cancellationToken);
        var batches = withSeed.Select(b =>
        {
            var left = NurseryRules.Remaining(b.Survivors ?? 0m, seeded.GetValueOrDefault(b.Id));
            var held = reserved.GetValueOrDefault(b.Id);
            return new WorkDayPlanSeedingBatch(b.Id, b.Code, b.CompletedOn, left, held, Math.Max(0m, left - held));
        }).ToList();
        return new WorkDayPlanSeedingOptions(zoneId, nurserySeed || facts.Any(f => f.Facts is { OpenCycle: true, FromNursery: false, HasStockedLot: true }), options, batches);
    }

    /// <summary>409 (MSG-GEN-09 with the reason code) when no session can be recorded on the raft, else null.</summary>
    public async Task<AppError?> RefusalAsync(Raft raft, DateOnly? date, CancellationToken cancellationToken)
    {
        var options = await OptionsAsync(raft.ZoneId, date, null, cancellationToken);
        var entry = options.Rafts.FirstOrDefault(r => r.Id == raft.Id);
        return entry is null || entry.CanSeed ? null : WorkDayPlanStaffingService.Refused(entry.Reason!, entry.ReasonCode!);
    }
}
