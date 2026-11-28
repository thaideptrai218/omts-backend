using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Cultivation.Nursery;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Cultivation.Seeding;
using OMTS.Domain.Constants;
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
    LaneStateReader laneStates,
    TimeProvider timeProvider)
{
    public const string NoSeedLot = "NO_SEED_LOT";
    public const string NoFreeLane = "NO_FREE_LANE";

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

    /// <summary>The rafts In Use of the zone with whether each can be seeded, and whether the zone has seed to hang at all. Lanes are read as of the day (never later than today).</summary>
    public async Task<WorkDayPlanSeedingOptions> OptionsAsync(Guid zoneId, DateOnly? date, CancellationToken cancellationToken)
    {
        var today = timeProvider.Today();
        var day = date is { } d && d < today ? d : today;
        var inUse = (await rafts.ListByZoneAsync(zoneId, StatusIds.Usage.InUse, cancellationToken)).ToList();
        var days = inUse.Count == 0 ? new Dictionary<Guid, LaneDay>() : (await laneStates.ReadManyAsync(inUse, day, cancellationToken)).ToDictionary(p => p.Key, p => p.Value);

        var ready = await nurseries.CompletedAsync(zoneId, null, cancellationToken);
        var seeded = await nurseries.SeededByBatchAsync(ready.Select(b => b.Id).ToList(), null, cancellationToken);
        var nurserySeed = ready.Any(b => NurseryRules.Remaining(b.Survivors ?? 0m, seeded.GetValueOrDefault(b.Id)) > 0);

        var facts = new List<(Raft Raft, SeedingRaftFacts Facts)>();
        bool? stocked = null;
        foreach (var raft in inUse)
        {
            var open = await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken);
            var cycle = open is null ? null : await cycles.GetAsync(open.Id, cancellationToken);
            var completed = cycle?.SeedingCompletedOn is not null;
            var fromNursery = cycle?.NurseryBatchId is not null;
            var pool = 0m;
            if (cycle?.NurseryBatchId is { } batchId)
            {
                var batch = await nurseries.GetForPoolAsync(batchId, cancellationToken);
                pool = batch is null ? 0m : NurseryRules.PoolRemaining(batch, (await nurseries.SeededByBatchAsync([batch.Id], null, cancellationToken)).GetValueOrDefault(batch.Id)) ?? 0m;
            }

            if (cycle is not null && !fromNursery)
            {
                stocked ??= (await lots.ListOfferedAsync(Guid.Empty, cancellationToken)).Any(l => l.QuantityReceived - l.QuantityReturned - l.QuantityConsumed > 0);
            }

            var lanes = days.TryGetValue(raft.Id, out var laneDay) ? SeedingLaneRules.SeedableNumbers(raft, laneDay, completed).Count : 0;
            facts.Add((raft, new SeedingRaftFacts(cycle is not null, fromNursery, completed, pool, nurserySeed, stocked == true, lanes)));
        }

        var options = facts.Select(f =>
        {
            var verdict = Verdict(f.Raft.Code, f.Facts);
            return new WorkDayPlanSeedingRaft(f.Raft.Id, f.Raft.Code, verdict is null, verdict?.Code, verdict?.Text);
        }).ToList();
        return new WorkDayPlanSeedingOptions(zoneId, nurserySeed || facts.Any(f => f.Facts is { OpenCycle: true, FromNursery: false, HasStockedLot: true }), options);
    }

    /// <summary>409 (MSG-GEN-09 with the reason code) when no session can be recorded on the raft, else null.</summary>
    public async Task<AppError?> RefusalAsync(Raft raft, DateOnly? date, CancellationToken cancellationToken)
    {
        var options = await OptionsAsync(raft.ZoneId, date, cancellationToken);
        var entry = options.Rafts.FirstOrDefault(r => r.Id == raft.Id);
        return entry is null || entry.CanSeed ? null : WorkDayPlanStaffingService.Refused(entry.Reason!, entry.ReasonCode!);
    }
}
