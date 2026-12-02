using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// What a harvest plan line asks of its work-day plan: the people needed and the person in charge; null = leave as it is (a new plan starts with 1 person and the default person in charge).
/// <paramref name="PlanResponsibleId"/>: the person in charge of the harvest plan, for a new line that names no one, when they may be in charge in its zone.
/// </summary>
public sealed record HarvestLineStaffing(int? RequiredPeople, Guid? ResponsibleAccountId, Guid? PlanResponsibleId = null);

/// <summary>
/// Each line of a harvest plan (KHT) has exactly one work-day plan of kind Harvest, made, moved and cancelled with the line: its day and time are the planned time of the harvest plan, its place the raft of the line, its
/// person in charge the one the Owner names on the line (an Owner or a Zone Manager of the raft's zone), else the Zone Manager of the zone (the Owner when the zone has none). "Chốt kế hoạch" of the harvest plan locks the
/// crews of its lines (<see cref="LockForConfirmAsync"/>); a plan still short of people is locked only after a confirmation.
/// Nothing here saves: the harvest plan service saves with its own change.
/// </summary>
public sealed class WorkDayPlanHarvestLink(
    IWorkDayPlanRepository plans,
    WorkDayPlanCodeService codes,
    WorkDayPlanAccess access,
    WorkDayPlanStaffingService staffing,
    WorkDayPlanCrudService crud,
    WorkDayPlanSettler settler,
    IJobTypeRepository jobTypes,
    ICurrentUser user,
    AuditLogService audit,
    IUnitOfWork unitOfWork)
{
    /// <summary>
    /// Makes the plan of every line that has none, and gives a line the people and the person in charge asked for (<paramref name="staffingByLine"/> by line number; a new plan starts with 1 person, which keeps it short until
    /// people are chosen, and with the Zone Manager of the raft's zone in charge, the Owner when the zone has none). The lines come with their plan (<see cref="HarvestPlanLine.WorkDayPlan"/>) loaded.
    /// A new plan stores the job type In Use that holds the Harvest kind; with none the plan is still made (the harvest plan is not held up by it) and choosing its people answers MSG-GEN-09 until there is one.
    /// </summary>
    public async Task EnsurePlansAsync(HarvestPlan harvest, IReadOnlyDictionary<int, HarvestLineStaffing> staffingByLine, CancellationToken cancellationToken)
    {
        JobType? harvestJob = null;
        foreach (var line in harvest.Lines.OrderBy(l => l.LineNumber))
        {
            var (asked, inCharge, ofPlan) = staffingByLine.GetValueOrDefault(line.LineNumber) ?? new HarvestLineStaffing(null, null);
            if (line.WorkDayPlan is { } existing)
            {
                if (!WorkDayPlanRules.Open(existing.Status))
                {
                    continue;
                }

                if (asked is { } people && people != existing.RequiredPeople)
                {
                    existing.RequiredPeople = people;
                    await settler.SettleAsync(existing, cancellationToken);
                }

                if (inCharge is { } who && who != existing.ResponsibleAccountId && await access.InChargeOfHarvestAsync(existing.ZoneId, who, cancellationToken) is { } account)
                {
                    (existing.ResponsibleAccountId, existing.ResponsibleAccount) = (account.Id, account);
                    unitOfWork.MarkChanged(existing);
                }

                continue;
            }

            harvestJob ??= await jobTypes.FindInUseByPlanKindAsync(WorkDayPlanKind.Harvest, null, cancellationToken);
            var chosen = (inCharge ?? ofPlan) is { } named ? await access.InChargeOfHarvestAsync(line.Raft.ZoneId, named, cancellationToken) : null;
            var responsible = chosen?.Id ?? await access.ResponsibleForHarvestAsync(line.Raft.ZoneId, harvest.Executor, user.AccountId, cancellationToken) ?? harvest.CreatedByAccountId;
            var plan = new WorkDayPlan
            {
                Code = await codes.NextAsync(cancellationToken),
                Kind = WorkDayPlanKind.Harvest,
                Status = WorkDayPlanStatus.Staffing,
                WorkDate = harvest.PlannedDate,
                StartsAt = harvest.PlannedAt,
                ZoneId = line.Raft.ZoneId,
                Zone = line.Raft.Zone,
                RaftId = line.RaftId,
                Raft = line.Raft,
                HarvestPlanLineId = line.Id,
                HarvestPlanLine = line,
                CreatorAccountId = user.AccountId ?? harvest.CreatedByAccountId,
                ResponsibleAccountId = responsible,
                ResponsibleAccount = chosen!,
                RequiredPeople = asked ?? 1,
                ClientOperationId = Guid.NewGuid(),
                JobTypeId = harvestJob?.Id,
            };
            plans.Add(plan);
            line.WorkDayPlan = plan;
            audit.Record(new AuditEntry("WorkDayPlan.Created", nameof(WorkDayPlan))
            {
                RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, After = new { plan.Code, Kind = plan.Kind.ToString(), plan.WorkDate, plan.RaftId, plan.RequiredPeople, HarvestPlan = harvest.Code },
            });
        }
    }

    /// <summary>
    /// The plans carry the harvest plan's changes, checked before anything changes: a line kept moves to the new time (and to its new raft when it changed), with the people on it; a line taken out has its plan cancelled and its
    /// assignments removed (unless the person checked in). A refusal (someone checked in, has other work on the new day, the day or the pay period is closed) is the answer and leaves everything as it is.
    /// </summary>
    /// <param name="keptLines">Each line that stays, with the raft it has after the change.</param>
    public async Task<AppError?> FollowAsync(HarvestPlan harvest, DateTimeOffset newPlannedAt, DateOnly newDate, IReadOnlyDictionary<Guid, Raft> keptLines, CancellationToken cancellationToken)
    {
        var open = harvest.Lines.Where(l => l.WorkDayPlan is { } w && WorkDayPlanRules.Open(w.Status)).ToList();
        var changedLines = new HashSet<Guid>();
        foreach (var line in open)
        {
            var plan = line.WorkDayPlan!;
            if (!keptLines.TryGetValue(line.Id, out var raft))
            {
                continue;
            }

            if (plan.WorkDate != newDate || plan.StartsAt != newPlannedAt || plan.RaftId != raft.Id)
            {
                changedLines.Add(line.Id);
            }

            if (await staffing.FollowPlaceAsync(plan, newDate, newPlannedAt, plan.ExpectedEndAt, raft.ZoneId, raft.Id, cancellationToken) is { } refused)
            {
                return refused;
            }
        }

        foreach (var line in open)
        {
            var plan = line.WorkDayPlan!;
            if (keptLines.TryGetValue(line.Id, out var raft))
            {
                var changed = changedLines.Contains(line.Id);
                plan.WorkDate = newDate;
                plan.StartsAt = newPlannedAt;
                (plan.ZoneId, plan.Zone, plan.RaftId, plan.Raft) = (raft.ZoneId, raft.Zone, raft.Id, raft);
                unitOfWork.MarkChanged(plan);
                if (changed)
                {
                    await staffing.PlanChangedAsync(plan, cancellationToken);
                }

                continue;
            }

            await staffing.ReleaseAssignmentsAsync(plan, cancellationToken);
            crud.Cancel(plan, $"Dòng bè {line.Raft.Code} đã bị bỏ khỏi kế hoạch thu hoạch {harvest.Code}.");
            plan.HarvestPlanLineId = null;
            plan.HarvestPlanLine = null;
        }

        return null;
    }

    /// <summary>The harvest plan is cancelled: its plans are cancelled with their assignments (removed unless the person checked in).</summary>
    public async Task CancelAsync(HarvestPlan harvest, string reason, CancellationToken cancellationToken)
    {
        foreach (var plan in harvest.Lines.Select(l => l.WorkDayPlan).OfType<WorkDayPlan>().Where(p => WorkDayPlanRules.Open(p.Status)))
        {
            await staffing.ReleaseAssignmentsAsync(plan, cancellationToken);
            crud.Cancel(plan, $"Kế hoạch thu hoạch {harvest.Code} đã hủy: {reason}");
        }
    }

    /// <summary>
    /// Lines of the harvest plan are closed without a lot: the work-day plans of theirs still open are cancelled with their assignments (removed unless the person checked in), and the people on them are told.
    /// </summary>
    public async Task CancelLinesAsync(HarvestPlan harvest, IEnumerable<HarvestPlanLine> lines, string reason, CancellationToken cancellationToken)
    {
        foreach (var plan in lines.Select(l => l.WorkDayPlan).OfType<WorkDayPlan>().Where(p => WorkDayPlanRules.Open(p.Status)).ToList())
        {
            await staffing.ReleaseAssignmentsAsync(plan, cancellationToken);
            crud.Cancel(plan, $"Kế hoạch thu hoạch {harvest.Code}: {reason}.");
        }
    }

    /// <summary>The account named to be in charge of a line in <paramref name="zoneId"/>, when it may be (an active Owner or Zone Manager of the zone); otherwise null.</summary>
    public Task<Domain.Entities.Identity.Account?> InChargeOfHarvestAsync(Guid zoneId, Guid accountId, CancellationToken cancellationToken) =>
        access.InChargeOfHarvestAsync(zoneId, accountId, cancellationToken);

    /// <summary>
    /// "Chốt kế hoạch" locks the crews: every open work-day plan of the lines that is Staffing or Ready is locked as <c>POST work-day-plans/{id}/lock</c> does (the waiting invitations end, the team is told, the person
    /// in charge gets the work order); plans already Locked or running stay as they are, and a line with no plan is left alone. A plan that cannot be locked (its day has passed) refuses the whole confirmation before any
    /// plan is touched; plans short of people answer 409 CONFIRM_SHORT (<c>plans</c>: <c>planId</c>, <c>planCode</c>, <c>raftCode</c>, <c>required</c>, <c>present</c>, <c>missing</c>) unless <paramref name="confirmShort"/>.
    /// Nothing is saved: the harvest plan service saves in its transaction and then queues the work orders (<see cref="QueueWorkOrder"/>).
    /// </summary>
    public async Task<(IReadOnlyList<WorkDayPlan> Locked, AppError? Error)> LockForConfirmAsync(HarvestPlan harvest, bool confirmShort, CancellationToken cancellationToken)
    {
        var open = harvest.Lines.OrderBy(l => l.LineNumber)
            .Where(l => l.WorkDayPlan is { Status: WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready }).Select(l => (Line: l, Plan: l.WorkDayPlan!)).ToList();
        foreach (var (_, plan) in open)
        {
            if (staffing.LockRefusal(plan) is { } refused)
            {
                return ([], refused);
            }
        }

        var shortPlans = open.Where(x => WorkDayPlanRules.Missing(x.Plan) > 0).ToList();
        if (shortPlans.Count > 0 && !confirmShort)
        {
            var sentence = string.Join(", bè ", shortPlans.Select(x => $"{x.Line.Raft.Code} còn thiếu {WorkDayPlanRules.Missing(x.Plan)} người ({WorkDayPlanRules.Present(x.Plan)}/{x.Plan.RequiredPeople})"));
            return ([], AppError.Conflict(
                UserMessages.WorkPlanRefused($"Bè {sentence}. Bạn vẫn muốn chốt kế hoạch {harvest.Code}?"),
                new Dictionary<string, object?>
                {
                    ["reasonCode"] = "CONFIRM_SHORT",
                    ["plans"] = shortPlans.Select(x => new ShortWorkDayPlan(
                        x.Plan.Id, x.Plan.Code, x.Line.Raft.Code, x.Plan.RequiredPeople, WorkDayPlanRules.Present(x.Plan), WorkDayPlanRules.Missing(x.Plan))).ToList(),
                }));
        }

        foreach (var (_, plan) in open)
        {
            await staffing.StageLockAsync(plan, cancellationToken);
        }

        return (open.Select(x => x.Plan).ToList(), null);
    }

    /// <summary>Queues the ZNS work order of each plan locked by <see cref="LockForConfirmAsync"/>, once the confirmation is saved.</summary>
    public void QueueWorkOrder(WorkDayPlan plan) => staffing.QueueWorkOrder(plan);

    /// <summary>The plans of the harvest plan that are short of people, as sentences for the answer of "Giao": "Bè B01 (KNL000007) còn thiếu 2 người".</summary>
    public static IReadOnlyList<string> ShortWarnings(HarvestPlan harvest) => harvest.Lines.OrderBy(l => l.LineNumber)
        .Where(l => l.WorkDayPlan is { } w && WorkDayPlanRules.IsShort(w))
        .Select(l => $"Bè {l.Raft.Code} ({l.WorkDayPlan!.Code}) còn thiếu {WorkDayPlanRules.Missing(l.WorkDayPlan)} người.").ToList();
}
