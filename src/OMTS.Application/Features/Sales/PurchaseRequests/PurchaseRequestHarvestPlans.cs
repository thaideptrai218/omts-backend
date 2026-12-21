using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// Owner decision of 29/11/2026: the harvest of a request is planned before the request is accepted, with a work day plan of kind Harvest (Thu hoạch) made for the request on a raft
/// (LABOR-17), whose people are invited and confirmed as on any work day plan. The Owner accepts the request only once that plan has enough people (Ready or later). A request whose
/// order is served by a harvest plan (KHT, the web) is accepted the same way once the work day plan of every line of it has enough people.
/// </summary>
public sealed class PurchaseRequestHarvestPlans(
    ISalesOrderRepository orders, IHarvestPlanRepository harvestPlans, IWorkDayPlanRepository workDayPlans, WorkDayPlanCrudService workDayPlanChanges, WorkDayPlanStaffingService staffing)
{
    /// <summary>The field a refusal names: the work day plan of the request.</summary>
    public const string WorkPlanField = "Work plan";

    /// <summary>
    /// The work day the harvest work day plan of the request is on, which a pickup date proposed, sent back or accepted may not be before; null when the request has none.
    /// </summary>
    public async Task<DateOnly?> PlannedWorkDateAsync(PurchaseRequest request, CancellationToken cancellationToken) =>
        (await workDayPlans.HarvestForPurchaseAsync(request.Id, cancellationToken))?.WorkDate;

    /// <summary>
    /// The request is staffed the older way (shifts asked for its cages, decision of 31/10/2026): the cages and date of that staffing are kept, so no other terms are
    /// proposed. A harvest work day plan or a harvest plan (KHT) does not stop a proposal (owner decisions of 29/11/2026).
    /// </summary>
    public async Task<bool> HasOlderStaffingAsync(PurchaseRequest request, CancellationToken cancellationToken) =>
        request.ShiftInvitations.Count > 0 || await workDayPlans.ForPurchaseAsync(request.Id, cancellationToken) is not null;

    /// <summary>The request has a harvest planned: its own work day plan, or a harvest plan (KHT) of its order that is not cancelled.</summary>
    public async Task<bool> HasPlanAsync(PurchaseRequest request, CancellationToken cancellationToken) =>
        await workDayPlans.HarvestForPurchaseAsync(request.Id, cancellationToken) is not null || (await PlansAsync(request, cancellationToken)).Count > 0;

    /// <summary>
    /// Null when the request may be accepted: its harvest work day plan has enough people, or else a harvest plan that is not cancelled serves its order and the work day plan of
    /// every line of it has enough people. Otherwise 400 MSG-GEN-01 on <see cref="WorkPlanField"/>, saying which is missing.
    /// </summary>
    public async Task<AppError?> AcceptRefusalAsync(PurchaseRequest request, CancellationToken cancellationToken)
    {
        if (await workDayPlans.HarvestForPurchaseAsync(request.Id, cancellationToken) is { } own)
        {
            return WorkDayPlanRules.IsStaffed(own.Status) ? null : Short;
        }

        var plans = await PlansAsync(request, cancellationToken);
        if (plans.Count == 0)
        {
            return AppError.Invalid(WorkPlanField, "The request has no harvest work day plan yet: plan its harvest first.");
        }

        var lines = plans.SelectMany(p => p.Lines).ToList();
        return lines.Count == 0 || lines.Any(l => l.WorkDayPlan is not { } plan || !WorkDayPlanRules.IsStaffed(plan.Status)) ? Short : null;
    }

    /// <summary>
    /// The request was declined, cancelled, or its proposal refused: its harvest work day plan is cancelled with it while the work has not started, so its people are free that
    /// day. A plan that started stays, for the people who checked in. The caller saves.
    /// </summary>
    public async Task CancelPlanAsync(PurchaseRequest request, string? reason, CancellationToken cancellationToken)
    {
        if (await workDayPlans.HarvestForPurchaseAsync(request.Id, cancellationToken) is { Status: WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready or WorkDayPlanStatus.Locked } own)
        {
            // The people of the plan are told, and their assignments of the day (without a check-in) are released, as when any plan is cancelled.
            await staffing.ReleaseAssignmentsAsync(own, cancellationToken);
            workDayPlanChanges.Cancel(own, $"Yêu cầu mua {request.Code} không còn.{(reason is null ? "" : " " + reason)}");
        }
    }

    private static AppError Short => AppError.Invalid(WorkPlanField, "The harvest work day plan of the request does not have enough people yet.");

    // The harvest plans of the order the request made (a request has at most one order), with their lines and work day plans; none when the request made no order.
    private async Task<IReadOnlyList<HarvestPlan>> PlansAsync(PurchaseRequest request, CancellationToken cancellationToken)
    {
        if (await orders.FindByPurchaseRequestAsync(request.Id, cancellationToken) is not { } order)
        {
            return [];
        }

        var result = new List<HarvestPlan>();
        foreach (var planId in (await harvestPlans.PlansOfOrdersAsync([order.Id], cancellationToken))
            .Where(p => p.StatusId != StatusIds.HarvestPlan.Cancelled).Select(p => p.PlanId).Distinct())
        {
            if (await harvestPlans.GetForEditAsync(planId, cancellationToken) is { } plan)
            {
                result.Add(plan);
            }
        }

        return result;
    }
}
