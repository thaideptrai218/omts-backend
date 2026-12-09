using Microsoft.Extensions.Options;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>"WorkPlans" section of the configuration.</summary>
public sealed class WorkPlanOptions
{
    public const string SectionName = "WorkPlans";

    /// <summary>
    /// On (the default): a field job is checked in only on a plan that is not cancelled, and a harvest lot, seeding session or nursery batch is recorded only from a plan of its kind and place. A plan short of people never stops either.
    /// Off: both gates are open and work goes the old way; a plan id that a record still names is used for its crew and its completion. (Nothing starts a plan that is not locked, whatever this says.)
    /// </summary>
    public bool RequirePlan { get; set; } = true;
}

/// <summary>The plan a record is saved from and the crew it gives the record: the confirmed people of the plan that have an assignment.</summary>
public sealed record PlanRecording(WorkDayPlan Plan, IReadOnlyList<Employee> Crew);

/// <summary>
/// Applies <see cref="WorkDayPlanGateRules"/> to the data: the check-in gate of the attendance, and the recording gate of the harvest lot, the seeding session and the nursery batch. The setting
/// <see cref="WorkPlanOptions.RequirePlan"/> turns the gates off. Nothing is saved here: a plan completed by a record is saved with the record.
/// </summary>
public sealed class WorkDayPlanGates(IOptions<WorkPlanOptions> options, IWorkDayPlanRepository plans, AuditLogService audit, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    /// <summary>The gates are on.</summary>
    public bool Required => options.Value.RequirePlan;

    /// <summary>
    /// The check-in gate for the people who are about to be checked in, each by their latest job period of the day: a field job with no plan or a plan that is Cancelled is refused (409), so nobody
    /// is checked in. A plan short of people is not refused. Staff attendance without a raft and other job types are not asked.
    /// </summary>
    public async Task<AppError?> CheckInAsync(IEnumerable<WorkAssignment> current, CancellationToken cancellationToken)
    {
        if (!Required)
        {
            return null;
        }

        var found = new Dictionary<Guid, WorkDayPlan?>();
        foreach (var assignment in current.Where(a => WorkDayPlanGateRules.IsFieldJob(a.JobType)))
        {
            WorkDayPlan? plan = null;
            if (assignment.WorkDayPlanId is { } planId && !found.TryGetValue(planId, out plan))
            {
                plan = await plans.GetForEditAsync(planId, cancellationToken);
                found[planId] = plan;
            }

            if (WorkDayPlanGateRules.CheckIn(assignment, plan) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }

    /// <summary>
    /// The plan a seeding session or a nursery batch is saved from. With no plan: 409 PLAN_REQUIRED while the gates are on, else (null, null) and the record goes the old way. 400 when the plan does not exist.
    /// </summary>
    /// <param name="zoneId">The zone of the record.</param>
    /// <param name="raftId">The raft of the seeding session; null for a nursery batch, which is in a zone.</param>
    public async Task<(PlanRecording? Recording, AppError? Error)> ForRecordAsync(
        Guid? planId, WorkDayPlanKind kind, Guid zoneId, Guid? raftId, CancellationToken cancellationToken, NurseryPlanAction? nurseryAction = null)
    {
        if (planId is null)
        {
            return Required ? (null, WorkDayPlanGateRules.NoPlan(kind)) : (null, null);
        }

        var plan = await plans.GetForEditAsync(planId.Value, cancellationToken);
        if (plan is null)
        {
            return (null, AppError.Invalid(PlanField));
        }

        return WorkDayPlanGateRules.ForRecord(plan, kind, zoneId, raftId, nurseryAction, timeProvider.Today()) is { } refused
            ? (null, refused)
            : (new PlanRecording(plan, WorkDayPlanGateRules.CrewOf(plan)), null);
    }

    /// <summary>
    /// The plan a nursery batch is completed from (the survivors are recorded from a plan of action Complete for that batch, BR-NURSERY-02). With no plan: 409 PLAN_REQUIRED while the gates are on, else (null, null) and the
    /// batch completes the old way. 400 when the plan does not exist; 409 PLAN_MISMATCH for a plan of another action, zone or batch.
    /// </summary>
    public async Task<(WorkDayPlan? Plan, AppError? Error)> ForNurseryCompletionAsync(Guid? planId, NurseryBatch batch, CancellationToken cancellationToken)
    {
        if (planId is null)
        {
            return Required ? (null, WorkDayPlanGateRules.NoPlan(WorkDayPlanKind.Nursery)) : (null, null);
        }

        var plan = await plans.GetForEditAsync(planId.Value, cancellationToken);
        if (plan is null)
        {
            return (null, AppError.Invalid(PlanField));
        }

        var refused = WorkDayPlanGateRules.ForRecord(plan, WorkDayPlanKind.Nursery, batch.ZoneId, null, NurseryPlanAction.Complete, timeProvider.Today())
            ?? WorkDayPlanGateRules.NurseryCompletionBatch(plan, batch.Id, batch.Code);
        return refused is not null ? (null, refused) : (plan, null);
    }

    /// <summary>
    /// The plan a harvest lot is saved from: the plan of the line of the harvest plan the lot is recorded from. A <paramref name="requestedPlanId"/> that is not that plan is refused (409 PLAN_MISMATCH). A line with no
    /// plan is refused (409 PLAN_REQUIRED) while the gates are on.
    /// </summary>
    public (PlanRecording? Recording, AppError? Error) ForHarvestLine(HarvestPlanLine line, Guid? requestedPlanId)
    {
        // With the requirement off a lot that names no plan goes the old way: the crew is the one sent and no plan is involved.
        if (!Required && requestedPlanId is null)
        {
            return (null, null);
        }

        var plan = line.WorkDayPlan;
        if (requestedPlanId is { } asked && asked != plan?.Id)
        {
            return (null, WorkDayPlanGateRules.NotThePlanOfLine(line, asked));
        }

        if (plan is null)
        {
            return Required ? (null, WorkDayPlanGateRules.NoPlan(WorkDayPlanKind.Harvest)) : (null, null);
        }

        var today = timeProvider.Today();
        // A lot is recorded on the day of its plan: a plan of a later day is refused (PLAN_NOT_RUNNING) on every path that records a lot.
        var refused = WorkDayPlanGateRules.ForRecord(plan, WorkDayPlanKind.Harvest, line.Raft.ZoneId, line.RaftId, today: today) ?? WorkDayPlanGateRules.LockedDate(plan, null, today).Error;
        return refused is not null
            ? (null, refused)
            : (new PlanRecording(plan, WorkDayPlanGateRules.CrewOf(plan)), null);
    }

    /// <summary>
    /// A harvest lot that names no line of a harvest plan (the old raft and lane path). While the plans are required there is always a plan: 409 MSG-GEN-09 <c>PLAN_REQUIRED</c>; otherwise
    /// <paramref name="whenNotRequired"/>, the refusal that was given before the work-day plans.
    /// </summary>
    public AppError HarvestWithoutLine(AppError whenNotRequired) => Required ? WorkDayPlanGateRules.NoPlan(WorkDayPlanKind.Harvest) : whenNotRequired;

    /// <summary>A record saved from the plan completes it, audited. Nothing is saved.</summary>
    public void Complete(WorkDayPlan plan, string reason)
    {
        if (!WorkDayPlanRules.Open(plan.Status))
        {
            return;
        }

        var from = plan.Status;
        WorkDayPlanRules.MarkCompleted(plan, timeProvider.GetUtcNow());
        unitOfWork.MarkChanged(plan);
        audit.Record(new AuditEntry("WorkDayPlan.StatusChanged", nameof(WorkDayPlan))
        {
            RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { Status = from.ToString() }, After = new { Status = plan.Status.ToString() }, Reason = reason,
        });
    }

    public const string PlanField = "Work day plan";
}
