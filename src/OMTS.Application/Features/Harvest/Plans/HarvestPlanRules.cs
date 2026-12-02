using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>What the rules need to know of a line: whether its lot is recorded, how many lanes it plans, how many of them are left out, and whether it was closed because the plan had enough cages.</summary>
public sealed record PlanLineFacts(bool HasLot, int LaneCount, int SkippedCount, bool Closed = false);

/// <summary>What the caller may do with a plan, which has the zones of its lines: the Owner everything; a Zone Manager only harvests (HARVESTS Create in a zone of a line it sees). Edit and Delete need the right in every zone of the plan.</summary>
public sealed record HarvestPlanCaller(bool IsOwner, bool CanEdit, bool CanDelete);

/// <summary>A lane of one raft that two open plans both want.</summary>
public sealed record LaneClash(Guid RaftId, IReadOnlyList<Guid> LaneIds, string OtherPlanCode);

/// <summary>
/// The rules of a harvest plan as pure functions, so they are unit tested and every screen gives one answer: the state of a lane and a line, the moves of the status that follow a lot or a lane left out,
/// and the buttons of a caller.
/// </summary>
public static class HarvestPlanRules
{
    public const int MaxLines = 50;
    public const int MaxNoteLength = 1000;
    public const int MaxLineNoteLength = 500;
    public const int MaxSkipReasonLength = 500;
    /// <summary>The reason of the MSG-GEN-09 that refuses another order on a plan that has a lot.</summary>
    public const string OrderLockedReason = "PLAN_ORDER_LOCKED";

    /// <summary>A plan is made for exactly one sales order, so a lot recorded from it has the one customer of that order (decision of 02/12/2026).</summary>
    public static bool ServesOneOrder(IReadOnlyCollection<Guid> orderIds) => orderIds.Count == 1;

    /// <summary>
    /// Once a line has its lot the plan takes no other order: the lot was harvested for the customer of its order, who weighs it and agrees to the weighing. Taking orders off an older plan that has several is still
    /// allowed.
    /// </summary>
    public static bool OrderLocked(bool hasLot, IReadOnlyCollection<Guid> storedOrderIds, IReadOnlyCollection<Guid> wantedOrderIds) =>
        hasLot && storedOrderIds.Count > 0 && wantedOrderIds.Any(id => !storedOrderIds.Contains(id));

    /// <summary>Draft, Assigned (Đã chốt) or Harvesting: the plan is not over. Received and HandedOver are no longer reached (older plans were moved on): they count as open only so a plan not yet moved is never lost from a list.</summary>
    public static bool IsOpen(int statusId) =>
        statusId is StatusIds.HarvestPlan.Draft or StatusIds.HarvestPlan.Assigned or StatusIds.HarvestPlan.Received or StatusIds.HarvestPlan.Harvesting or StatusIds.HarvestPlan.HandedOver;

    /// <summary>The Owner changes a plan while it is open.</summary>
    public static bool AllowsEdit(int statusId) => IsOpen(statusId);

    /// <summary>"Chốt kế hoạch": a Draft is confirmed (status Assigned, "Đã chốt") once every line's work-day plan has its people.</summary>
    public static bool AllowsConfirm(int statusId) => statusId == StatusIds.HarvestPlan.Draft;

    /// <summary>A plan with no lot yet can be cancelled while it is open and none of its lines has a lot; the caller checks the lots.</summary>
    public static bool AllowsCancel(int statusId) => statusId is StatusIds.HarvestPlan.Draft or StatusIds.HarvestPlan.Assigned or StatusIds.HarvestPlan.Harvesting;

    /// <summary>
    /// Lots are recorded from the lines, and lanes left out, once the plan is confirmed (Assigned) or being harvested, and only from a line whose work-day plan has its people (Ready or InProgress: checked with the
    /// recording gate of the work-day plan).
    /// </summary>
    public static bool AllowsHarvest(int statusId) => statusId is StatusIds.HarvestPlan.Assigned or StatusIds.HarvestPlan.Harvesting;

    /// <summary>A lane left out is put back while the plan is confirmed or being harvested; a plan already completed opens again (Harvesting).</summary>
    public static bool AllowsUnskip(int statusId) => statusId is StatusIds.HarvestPlan.Assigned or StatusIds.HarvestPlan.Harvesting or StatusIds.HarvestPlan.Completed;

    /// <summary>The person in charge of the plan: who was chosen, else who made it.</summary>
    public static Guid InChargeOf(HarvestPlan plan) => plan.ResponsibleAccountId ?? plan.CreatedByAccountId;

    public static bool IsInCharge(HarvestPlan plan, Guid? accountId) => accountId == InChargeOf(plan);

    /// <summary>The plan has the cages its order asks for; never when the order does not say them in cages.</summary>
    public static bool EnoughCages(decimal? orderedCages, decimal harvestedCages) => orderedCages is > 0m && harvestedCages >= orderedCages;

    public static HarvestPlanLaneState LaneState(bool inLot, bool skipped) =>
        inLot ? HarvestPlanLaneState.Harvested : skipped ? HarvestPlanLaneState.Skipped : HarvestPlanLaneState.Planned;

    /// <summary>The facts of a loaded line: its lot, its lanes and the lanes left out.</summary>
    public static PlanLineFacts FactsOf(HarvestPlanLine line) => new(line.Lot is not null, line.Lanes.Count, line.Lanes.Count(l => l.IsSkipped), line.IsClosed);

    /// <summary>A line is done with its lot, when it was closed ("Đã đủ lồng"), or when it has lanes and every one of them is left out.</summary>
    public static bool LineDone(PlanLineFacts line) => line.HasLot || line.Closed || (line.LaneCount > 0 && line.SkippedCount >= line.LaneCount);

    public static HarvestPlanLineState LineState(PlanLineFacts line) =>
        line.HasLot ? HarvestPlanLineState.Harvested : LineDone(line) ? HarvestPlanLineState.Skipped : HarvestPlanLineState.Open;

    /// <summary>A line with its lot or a lane left out can no longer be changed by the Owner.</summary>
    public static bool LineLocked(PlanLineFacts line) => line.HasLot || line.SkippedCount > 0;

    public static bool AllDone(IReadOnlyCollection<PlanLineFacts> lines) => lines.Count > 0 && lines.All(LineDone);

    /// <summary>The first lot or the first lane left out starts the harvest.</summary>
    public static bool Started(IReadOnlyCollection<PlanLineFacts> lines) => lines.Any(l => l.HasLot || l.SkippedCount > 0);

    /// <summary>
    /// The statuses a plan passes through after a lot, a lane left out or put back, or a change of its lines, in order (none when nothing moves). A confirmed plan (Assigned) becomes Harvesting with its first lot or lane left
    /// out, and Completed by itself when every line is done (a lot recorded, or every lane left out); a Harvesting plan completes the same way. A Completed plan that was whole before the change opens again (Harvesting) when
    /// a line is not done any more. A plan still in Received or HandedOver (older data) is settled the same way as a Harvesting one.
    /// </summary>
    /// <param name="allDoneBefore">Every line was done before this change; tells a Completed plan that was whole from one closed with lanes still to do.</param>
    public static IReadOnlyList<int> Settle(int statusId, IReadOnlyCollection<PlanLineFacts> lines, bool allDoneBefore)
    {
        var moves = new List<int>();
        var done = AllDone(lines);
        switch (statusId)
        {
            case StatusIds.HarvestPlan.Assigned or StatusIds.HarvestPlan.Received:
                if (Started(lines))
                {
                    moves.Add(StatusIds.HarvestPlan.Harvesting);
                    if (done)
                    {
                        moves.Add(StatusIds.HarvestPlan.Completed);
                    }
                }

                break;
            case StatusIds.HarvestPlan.Harvesting:
                if (done)
                {
                    moves.Add(StatusIds.HarvestPlan.Completed);
                }

                break;
            case StatusIds.HarvestPlan.HandedOver:
                moves.Add(done ? StatusIds.HarvestPlan.Completed : StatusIds.HarvestPlan.Harvesting);
                break;
            case StatusIds.HarvestPlan.Completed:
                if (!done && allDoneBefore)
                {
                    moves.Add(StatusIds.HarvestPlan.Harvesting);
                }

                break;
        }

        return moves;
    }

    /// <summary>
    /// The buttons of a plan for a caller. Edit and Confirm are the Owner's (HARVEST_PLANS Edit), Cancel needs Delete and a plan without a lot; Harvest and SkipLane need the right to harvest (HARVESTS Create) in a zone of
    /// the plan the caller sees, whether the caller is the Owner or a Zone Manager. There is no reception, hand-over or finish button: a plan completes by itself when every line is done.
    /// </summary>
    /// <param name="canHarvestNow">Some line the caller sees is still open and in a zone where the caller may harvest.</param>
    /// <param name="canFinish">The caller is in charge of the plan and it has the cages of its order (<see cref="EnoughCages"/>).</param>
    public static IReadOnlyList<HarvestPlanAction> AllowedActions(int statusId, HarvestPlanCaller caller, bool hasLot, bool canHarvestNow, bool canFinish = false)
    {
        var actions = new List<HarvestPlanAction>();
        var mayEdit = caller.IsOwner || caller.CanEdit;
        if (AllowsEdit(statusId) && mayEdit)
        {
            actions.Add(HarvestPlanAction.Edit);
        }

        if (AllowsConfirm(statusId) && mayEdit)
        {
            actions.Add(HarvestPlanAction.Confirm);
        }

        if (AllowsCancel(statusId) && !hasLot && (caller.IsOwner || caller.CanDelete))
        {
            actions.Add(HarvestPlanAction.Cancel);
        }

        if (AllowsHarvest(statusId) && canHarvestNow)
        {
            actions.Add(HarvestPlanAction.Harvest);
            actions.Add(HarvestPlanAction.SkipLane);
        }

        if (AllowsHarvest(statusId) && canFinish)
        {
            actions.Add(HarvestPlanAction.EnoughCages);
        }

        return actions;
    }

    /// <summary>
    /// The lanes the plan wants that another open plan already waits on, one clash per raft and other plan. <paramref name="claims"/> are the lanes of the other plans; <paramref name="wanted"/> the lanes of this one by raft.
    /// </summary>
    public static IReadOnlyList<LaneClash> Clashes(IEnumerable<(Guid RaftId, Guid LaneId, string PlanCode)> claims, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> wanted) =>
        claims
            .Where(c => wanted.TryGetValue(c.RaftId, out var lanes) && lanes.Contains(c.LaneId))
            .GroupBy(c => (c.RaftId, c.PlanCode))
            .Select(g => new LaneClash(g.Key.RaftId, g.Select(c => c.LaneId).Distinct().ToList(), g.Key.PlanCode))
            .ToList();
}
