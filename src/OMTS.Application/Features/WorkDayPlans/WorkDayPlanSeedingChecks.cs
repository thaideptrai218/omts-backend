using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Cultivation.Cycles;
using OMTS.Application.Features.Cultivation.Nursery;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Cultivation.Seeding;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>What decides whether a session can be recorded on a raft (the rules of <see cref="SeedingRecordService"/>), read for the plan of the raft.</summary>
/// <param name="OpenCycle">The raft has an Open cycle. Without one the first session opens a cycle of the kind of the batch it takes seed from.</param>
/// <param name="SeedingCompleted">The seeding of the open cycle is marked complete.</param>
/// <param name="ZoneHasSeed">A ready nursery batch of the zone has pieces left, of the kind the open cycle farms (any kind when the raft has no open cycle).</param>
/// <param name="KindName">The kind of oyster the open cycle farms; null when it has none or the raft has no open cycle.</param>
/// <param name="SeedableLanes">Lanes the next session can choose (<see cref="SeedingLaneRules.SeedableNumbers"/>).</param>
internal sealed record SeedingRaftFacts(bool OpenCycle, bool SeedingCompleted, bool ZoneHasSeed, string? KindName, int SeedableLanes);

/// <summary>What decides whether a nursery batch can be the source of a Seeding plan: its zone and status, the pieces its pool still holds and what the other open Seeding plans already expect from it.</summary>
internal readonly record struct SourceBatchFacts(Guid ZoneId, int StatusId, decimal PiecesLeft, decimal Reserved);

/// <summary>
/// Whether a Seeding plan can be made for a raft: the same rules the seeding session uses, so no plan is made for a place where the session would be refused. 409 with the reason code <c>NO_SEED_LOT</c> (no ready nursery
/// batch of the zone with pieces left, of the kind the raft farms) or <c>NO_FREE_LANE</c> (no lane of the raft can take a session now).
/// </summary>
public sealed class WorkDayPlanSeedingChecks(
    IRaftRepository rafts,
    ICultivationCycleQuery cycleQuery,
    ICultivationCycleRepository cycles,
    INurseryBatchRepository nurseries,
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

    /// <summary>The raft has an open cycle that farms another kind of oyster than the one the plan's source batch holds.</summary>
    public const string BatchOtherKind = "BATCH_OTHER_KIND";

    public const string SourceBatchField = "Source nursery batch";
    public const string ExpectedQuantityField = "Expected quantity";

    /// <summary>The verdict for one raft: null when a session can be recorded, else the reason code and the sentence.</summary>
    internal static (string Code, string Text)? Verdict(string raftCode, SeedingRaftFacts facts)
    {
        if (facts.OpenCycle && facts.SeedingCompleted)
        {
            return (NoFreeLane, $"Bè {raftCode} đã hoàn tất thả giống nên không ghi nhận thêm lần thả.");
        }

        if (!facts.ZoneHasSeed)
        {
            return (NoSeedLot, facts.KindName is { } kind
                ? $"Bè {raftCode} đang nuôi {kind} nhưng vùng chưa có đợt ươm {kind} nào đã xong còn giống để thả."
                : $"Bè {raftCode} chưa có lô giống để thả: cần một đợt ươm đã xong còn giống trong vùng.");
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
    /// A raft with an open cycle farms one kind of oyster and takes seed only from a batch of that kind; a raft with no open cycle takes any batch (the first session opens a cycle of the batch's kind), and a cycle with no
    /// kind yet takes any. Null when the plan's batch fits, else the reason code and the sentence naming both kinds.
    /// </summary>
    internal static (string Code, string Text)? KindVerdict(string raftCode, bool openCycle, Guid? cycleProductId, string? cycleKind, string batchCode, Guid? batchProductId, string? batchKind)
    {
        if (!openCycle || CycleKindRules.Matches(cycleProductId, batchProductId))
        {
            return null;
        }

        return (BatchOtherKind, $"Bè {raftCode} đang nuôi {cycleKind ?? "một loại hàu khác"}, còn đợt ươm {batchCode} là {batchKind ?? "loại hàu chưa rõ"}. Bè chỉ nhận giống cùng loại hàu.");
    }

    /// <summary>The kind of oyster of a nursery batch: the product its seed item sells as; null when the item has none. The batch comes with its seed lot, item and product.</summary>
    internal static (Guid? Id, string? Name) KindOf(NurseryBatch batch) => (batch.SeedLotLine.Item?.ProductId, batch.SeedLotLine.Item?.Product?.Name);

    /// <summary>409 BATCH_OTHER_KIND when the open cycle of the raft farms another kind of oyster than <paramref name="batch"/> holds, else null.</summary>
    public async Task<AppError?> KindRefusalAsync(Raft raft, NurseryBatch batch, CancellationToken cancellationToken)
    {
        var open = await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken);
        if (open is null)
        {
            return null;
        }

        var cycle = await cycles.GetAsync(open.Id, cancellationToken);
        var (batchProductId, batchKind) = KindOf(batch);
        return KindVerdict(raft.Code, cycle is not null, cycle?.ProductId, cycle?.Product?.Name, batch.Code, batchProductId, batchKind) is { } refused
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

    /// <summary>The rafts In Use of the zone with whether each can be seeded, whether the zone has seed to hang at all, and the ready nursery batches with seed left (each with its kind). Lanes are read as of the day (never later than today); <paramref name="exceptPlanId"/> is the plan being edited.</summary>
    public async Task<WorkDayPlanSeedingOptions> OptionsAsync(Guid zoneId, DateOnly? date, Guid? exceptPlanId, CancellationToken cancellationToken)
    {
        var today = timeProvider.Today();
        var day = date is { } d && d < today ? d : today;
        var inUse = (await rafts.ListByZoneAsync(zoneId, StatusIds.Usage.InUse, cancellationToken)).ToList();
        var days = inUse.Count == 0 ? new Dictionary<Guid, LaneDay>() : (await laneStates.ReadManyAsync(inUse, day, cancellationToken)).ToDictionary(p => p.Key, p => p.Value);

        var ready = await nurseries.CompletedAsync(zoneId, null, cancellationToken);
        var seeded = await nurseries.SeededByBatchAsync(ready.Select(b => b.Id).ToList(), null, cancellationToken);
        var withSeed = ready.Where(b => NurseryRules.Remaining(b.Survivors ?? 0m, seeded.GetValueOrDefault(b.Id)) > 0).ToList();

        var rows = new List<WorkDayPlanSeedingRaft>();
        foreach (var raft in inUse)
        {
            var open = await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken);
            var cycle = open is null ? null : await cycles.GetAsync(open.Id, cancellationToken);
            var completed = cycle?.SeedingCompletedOn is not null;
            var zoneHasSeed = withSeed.Any(b => CycleKindRules.Matches(cycle?.ProductId, KindOf(b).Id));
            var lanes = days.TryGetValue(raft.Id, out var laneDay) ? SeedingLaneRules.SeedableNumbers(raft, laneDay, completed).Count : 0;
            var verdict = Verdict(raft.Code, new SeedingRaftFacts(cycle is not null, completed, zoneHasSeed, cycle?.Product?.Name, lanes));
            rows.Add(new WorkDayPlanSeedingRaft(raft.Id, raft.Code, verdict is null, verdict?.Code, verdict?.Text, cycle?.ProductId, cycle?.Product?.Name));
        }

        var reserved = await plans.ReservedByBatchAsync(withSeed.Select(b => b.Id).ToList(), exceptPlanId, cancellationToken);
        var batches = withSeed.Select(b =>
        {
            var left = NurseryRules.Remaining(b.Survivors ?? 0m, seeded.GetValueOrDefault(b.Id));
            var held = reserved.GetValueOrDefault(b.Id);
            var (kindId, kindName) = KindOf(b);
            return new WorkDayPlanSeedingBatch(b.Id, b.Code, b.CompletedOn, left, held, Math.Max(0m, left - held), kindId, kindName);
        }).ToList();
        return new WorkDayPlanSeedingOptions(zoneId, withSeed.Count > 0, rows, batches);
    }

    /// <summary>409 (MSG-GEN-09 with the reason code) when no session can be recorded on the raft, else null.</summary>
    public async Task<AppError?> RefusalAsync(Raft raft, DateOnly? date, CancellationToken cancellationToken)
    {
        var options = await OptionsAsync(raft.ZoneId, date, null, cancellationToken);
        var entry = options.Rafts.FirstOrDefault(r => r.Id == raft.Id);
        return entry is null || entry.CanSeed ? null : WorkDayPlanStaffingService.Refused(entry.Reason!, entry.ReasonCode!);
    }
}
