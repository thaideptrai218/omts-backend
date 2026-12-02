using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>
/// "Đã đủ lồng" (decision of 02/12/2026): the cooperative harvests until the cages of the order are reached and then goes home, so the rafts not harvested yet are closed and the plan is completed. Only the person in
/// charge of the plan may, for the rafts of every zone of it; recording a lot stays with the zone. Each closed raft has its work-day plan cancelled (its people are told) and its lanes are free for another plan, as the
/// plan is no longer open.
/// </summary>
public sealed class HarvestPlanEnoughCagesService(
    IHarvestPlanRepository plans,
    HarvestPlanAccess access,
    HarvestPlanCageTargets targets,
    HarvestPlanProgress progress,
    HarvestPlanViews views,
    WorkDayPlanHarvestLink workPlans,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string NotInChargeReason = "NOT_IN_CHARGE_OF_PLAN";
    public const string CagesUnknownReason = "ORDER_CAGES_UNKNOWN";
    public const string NotEnoughReason = "NOT_ENOUGH_CAGES";

    /// <summary>
    /// Closes the rafts still open and completes the plan. 404 when the caller does not see the plan, 403 when the caller is not in charge of it, 409 MSG-GEN-09 when the plan is not being harvested, when the order does
    /// not say its cages (<see cref="CagesUnknownReason"/>) or when fewer cages than ordered are recorded (<see cref="NotEnoughReason"/>, with <c>orderedCages</c> and <c>harvestedCages</c>), MSG06 on a stale version.
    /// </summary>
    public Task<Result<HarvestPlanSaved>> FinishAsync(Guid planId, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => FinishCoreAsync(planId, request, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<HarvestPlanSaved>> FinishCoreAsync(Guid planId, HarvestPlanActionRequest request, CancellationToken cancellationToken)
    {
        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null || !await access.MayReadAsync(plan, cancellationToken))
        {
            return AppError.NotFound;
        }

        if (!HarvestPlanRules.IsInCharge(plan, currentUser.AccountId))
        {
            return new AppError(ErrorKind.Forbidden, UserMessages.NoPermission, new Dictionary<string, object?> { ["reasonCode"] = NotInChargeReason });
        }

        if (!HarvestPlanRules.AllowsHarvest(plan.StatusId))
        {
            return AppError.Conflict(UserMessages.WrongStatus($"{HarvestPlanCodeService.ObjectName} {plan.Code}", statusCatalog.DisplayNameOf(plan.StatusId)));
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (await targets.OfAsync(plan, cancellationToken) is not { } ordered)
        {
            return AppError.Conflict(
                UserMessages.HarvestRefused($"Đơn của kế hoạch {plan.Code} chưa quy ra số lồng nên không kết thúc được bằng «Đã đủ lồng»."),
                new Dictionary<string, object?> { ["reasonCode"] = CagesUnknownReason });
        }

        var harvested = HarvestPlanCageTargets.Harvested(plan);
        if (!HarvestPlanRules.EnoughCages(ordered, harvested))
        {
            return AppError.Conflict(
                UserMessages.HarvestRefused($"Kế hoạch {plan.Code} mới thu {harvested:0.##}/{ordered:0.##} lồng của đơn nên chưa kết thúc được."),
                new Dictionary<string, object?> { ["reasonCode"] = NotEnoughReason, ["orderedCages"] = ordered, ["harvestedCages"] = harvested });
        }

        var allDoneBefore = HarvestPlanProgress.AllDone(plan);
        var closing = plan.Lines.Where(l => !HarvestPlanRules.LineDone(HarvestPlanRules.FactsOf(l))).OrderBy(l => l.LineNumber).ToList();
        foreach (var line in closing)
        {
            line.ClosedAt = timeProvider.GetUtcNow();
            line.ClosedByAccountId = currentUser.AccountId;
        }

        await workPlans.CancelLinesAsync(plan, closing, "đã thu đủ số lồng của đơn", cancellationToken);
        progress.Settle(plan, allDoneBefore);
        audit.Record(new AuditEntry("HarvestPlan.FinishedWithEnoughCages", HarvestPlanService.RecordType)
        {
            RecordId = plan.Id, RecordCode = plan.Code, After = new { OrderedCages = ordered, HarvestedCages = harvested, ClosedRafts = closing.Select(l => l.Raft.Code).ToList() },
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SavedAsync(plan, cancellationToken);
    }

    private async Task<Result<HarvestPlanSaved>> SavedAsync(HarvestPlan plan, CancellationToken cancellationToken)
    {
        var saved = UserMessages.Saved(HarvestPlanCodeService.ObjectName);
        return new HarvestPlanSaved(await views.ViewAsync(plan, cancellationToken), saved.Text, saved.Code);
    }
}
