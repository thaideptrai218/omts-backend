using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>
/// Another order joins a harvest trip already planned (owner request of 03/12/2026): the Owner links the order to an open plan and adds the cages to harvest on lines that have no lot yet. It is the update of the plan with
/// nothing else changed, so no line can be dropped by a stale form and no crew moves; the person in charge of each line is told. A raft already recorded takes no more cages: a line is added by updating the plan, or a new plan is made.
/// A line with no expected cages keeps none (there is no number to add to); the notice still says how many are extra.
/// </summary>
public sealed class HarvestPlanJoinService(
    IHarvestPlanRepository plans, ISalesOrderRepository orders, HarvestPlanService harvestPlans, HarvestPlanAccess access, IStatusCatalog statusCatalog)
{
    public const string OrderField = "Sales order";
    public const string LinesField = "Lines";

    public async Task<Result<HarvestPlanSaved>> JoinAsync(Guid planId, JoinHarvestPlanRequest request, CancellationToken cancellationToken)
    {
        if (!await access.IsOwnerAsync(cancellationToken))
        {
            return AppError.Forbidden;
        }

        var sent = request.Lines ?? [];
        var invalid = new List<string>();
        if (request.SalesOrderId is null)
        {
            invalid.Add(OrderField);
        }

        if (string.IsNullOrWhiteSpace(request.RowVersion))
        {
            invalid.Add("Row version");
        }

        if (sent.Count == 0 || sent.Any(l => l.LineId is null) || sent.Select(l => l.LineId).Distinct().Count() != sent.Count)
        {
            invalid.Add(LinesField);
        }

        if (sent.Any(l => !HarvestQuantityRules.CagesAreWhole(l.ExtraCages)))
        {
            invalid.Add("Extra cages");
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null)
        {
            return AppError.NotFound;
        }

        if (!HarvestPlanRules.AllowsEdit(plan.StatusId))
        {
            return AppError.Conflict(UserMessages.WrongStatus($"{HarvestPlanCodeService.ObjectName} {plan.Code}", statusCatalog.DisplayNameOf(plan.StatusId)));
        }

        var order = await orders.GetForEditAsync(request.SalesOrderId!.Value, cancellationToken);
        if (order is null || order.StatusId is not (StatusIds.SalesOrder.Draft or StatusIds.SalesOrder.Delivering))
        {
            return AppError.InvalidFields([OrderField]);
        }

        if (plan.Orders.Any(o => o.OrderId == order.Id))
        {
            return AppError.Conflict(UserMessages.PlanOrderAlreadyPlanned(order.Code, plan.Code), new Dictionary<string, object?> { ["field"] = OrderField });
        }

        var products = order.Lines.Select(l => l.ProductId).ToHashSet();
        var extras = new Dictionary<Guid, decimal>();
        foreach (var entry in sent)
        {
            var line = plan.Lines.FirstOrDefault(l => l.Id == entry.LineId);
            if (line is null || (line.ExpectedProductId is { } farmed && !products.Contains(farmed)))
            {
                return AppError.InvalidFields([LinesField]);
            }

            if (HarvestPlanRules.LineLocked(HarvestPlanRules.FactsOf(line)) || (line.WorkDayPlan is { } work && !WorkDayPlanRules.Open(work.Status)))
            {
                return AppError.Conflict(UserMessages.PlanLineAlreadyHarvested(plan.Code, line.Raft.Code), new Dictionary<string, object?> { ["lineId"] = line.Id });
            }

            extras[line.Id] = entry.ExtraCages!.Value;
        }

        return await harvestPlans.UpdateAsync(planId, Changed(plan, order.Id, extras, request.RowVersion!), cancellationToken, extras);
    }

    /// <summary>The plan as stored, plus the order and the extra cages. Lanes, people and the person in charge are left out, which keeps them.</summary>
    private static SaveHarvestPlanRequest Changed(HarvestPlan plan, Guid orderId, IReadOnlyDictionary<Guid, decimal> extras, string rowVersion) => new(
        plan.Code,
        plan.PlannedAt,
        plan.Note,
        [.. plan.Orders.Select(o => o.OrderId), orderId],
        [.. plan.Lines.OrderBy(l => l.LineNumber).Select(l => new SaveHarvestPlanLineRequest(
            l.Id, l.RaftId, [], l.ExpectedCageCount is { } expected && extras.TryGetValue(l.Id, out var extra) ? expected + extra : l.ExpectedCageCount, l.Note))],
        rowVersion);
}
