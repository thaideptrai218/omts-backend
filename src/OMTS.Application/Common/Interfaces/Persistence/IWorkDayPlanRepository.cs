using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Common.Interfaces.Persistence;

/// <summary>The plans a list reads: the days, the zones (null = every zone), and optionally one kind and one status.</summary>
public sealed record WorkDayPlanFilter(DateOnly From, DateOnly To, IReadOnlyCollection<Guid>? ZoneIds, WorkDayPlanKind? Kind, WorkDayPlanStatus? Status);

/// <summary>The outsider lines a list reads: the plan days (null = any), the zones of the plans (null = every zone) and whether they are paid (null = both).</summary>
public sealed record OutsiderHireFilter(DateOnly? From, DateOnly? To, IReadOnlyCollection<Guid>? ZoneIds, bool? Paid);

/// <summary>The record a seeding or nursery plan produced: <c>Kind</c> is <c>SeedingRecord</c> or <c>NurseryBatch</c>; <c>Code</c> is the batch code (a seeding session has none); <c>CycleId</c> is the cycle of a seeding session.</summary>
public sealed record WorkDayPlanRecordRow(Guid PlanId, string Kind, Guid Id, string? Code, Guid? CycleId);

/// <summary>A work-day plan named on a record: its id and code.</summary>
public sealed record WorkDayPlanRef(Guid Id, string Code);

public interface IWorkDayPlanRepository
{
    // ---- The older plan made for a purchase request (the staffing of a request for cages) ----

    Task<WorkDayPlan?> ForPurchaseAsync(Guid purchaseRequestId, CancellationToken ct);

    /// <summary>
    /// The harvest work-day plan made for a purchase request on its own (owner decision of 29/11/2026), not cancelled, loaded as for an edit; null when it has none. A plan of
    /// the older staffing of a request (with a job type) or of a line of a harvest plan is not it.
    /// </summary>
    Task<WorkDayPlan?> HarvestForPurchaseAsync(Guid purchaseRequestId, CancellationToken ct);

    /// <summary>The harvest work-day plans made for these purchase requests on their own, not cancelled, read only: at most one per request.</summary>
    Task<IReadOnlyList<WorkDayPlan>> HarvestForPurchasesAsync(IReadOnlyCollection<Guid> purchaseRequestIds, CancellationToken ct);
    Task<IReadOnlyList<Account>> ResponsibleCandidatesAsync(CancellationToken ct);
    void Add(WorkDayPlan plan);

    // ---- The work-day plans (api/work-day-plans) ----

    /// <summary>The plan with its zone, raft, nursery batch, people in charge, harvest line (and its harvest plan), members (with employee and account) and outsider lines, tracked.</summary>
    Task<WorkDayPlan?> GetForEditAsync(Guid id, CancellationToken ct);

    /// <summary>The plan of a harvest plan line, as <see cref="GetForEditAsync"/>, tracked.</summary>
    Task<WorkDayPlan?> GetByLineForEditAsync(Guid lineId, CancellationToken ct);

    /// <summary>The plans of these lines, as <see cref="GetForEditAsync"/>, tracked.</summary>
    Task<IReadOnlyList<WorkDayPlan>> ListByLinesForEditAsync(IReadOnlyCollection<Guid> lineIds, CancellationToken ct);

    /// <summary>The plan of the creator with this client operation id, tracked.</summary>
    Task<WorkDayPlan?> FindOperationForEditAsync(Guid creatorId, Guid operationId, CancellationToken ct);

    /// <summary>Another plan with the code regardless of letter case; cancelled ones included. Untracked.</summary>
    Task<WorkDayPlan?> FindByCodeAsync(string code, Guid? exceptPlanId, CancellationToken ct);

    /// <summary>The plans of the days (and zones, kind and status) with their members and outsider lines, untracked, by date then code.</summary>
    Task<IReadOnlyList<WorkDayPlan>> ListAsync(WorkDayPlanFilter filter, CancellationToken ct);

    /// <summary>The ids of the plans that have an invitation past its deadline.</summary>
    Task<IReadOnlyList<Guid>> ListPlanIdsWithOverdueInvitationsAsync(DateTimeOffset now, CancellationToken ct);

    /// <summary>The members of these employees on the plans of the day other than <paramref name="exceptPlanId"/>, with their plan, tracked.</summary>
    Task<IReadOnlyList<WorkDayPlanMember>> ListMembersOnDayAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly day, Guid exceptPlanId, CancellationToken ct);

    /// <summary>
    /// The plans of <paramref name="from"/> or later this employee is on, in any status and any member state, with their zone, raft, job type, person in charge, members and outsider lines, untracked, by date
    /// then code.
    /// </summary>
    Task<IReadOnlyList<WorkDayPlan>> ListPlansOfEmployeeAsync(Guid employeeId, DateOnly from, CancellationToken ct);

    /// <summary>The outsider lines of the plans of the days that are not cancelled, with their plan, untracked.</summary>
    Task<IReadOnlyList<PlanOutsiderHire>> ListOutsiderHiresAsync(DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>The outsider lines of the plans that are not cancelled, with their plan, zone and raft, untracked, by plan date, plan code and creation.</summary>
    Task<IReadOnlyList<PlanOutsiderHire>> ListOutsiderLinesAsync(OutsiderHireFilter filter, CancellationToken ct);

    /// <summary>The outsider line with its plan (and the plan's people), tracked.</summary>
    Task<PlanOutsiderHire?> GetOutsiderForEditAsync(Guid id, CancellationToken ct);

    /// <summary>The code of a cash voucher by id, for the answer of an outsider line.</summary>
    Task<IReadOnlyDictionary<Guid, string>> VoucherCodesAsync(IReadOnlyCollection<Guid> voucherIds, CancellationToken ct);

    /// <summary>The seeding session or nursery batch recorded from each of these plans (one at most per plan), untracked.</summary>
    Task<IReadOnlyDictionary<Guid, WorkDayPlanRecordRow>> RecordsOfAsync(IReadOnlyCollection<Guid> planIds, CancellationToken ct);

    /// <summary>
    /// The pieces the open Seeding plans (Staffing, Ready, InProgress) expect from each of these nursery batches; a batch with none is left out. <paramref name="exceptPlanId"/> leaves one plan out (the one being changed).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, decimal>> ReservedByBatchAsync(IReadOnlyCollection<Guid> batchIds, Guid? exceptPlanId, CancellationToken ct);

    /// <summary>The pieces the open nursery Start plans (Staffing, Ready, InProgress) expect from each of these seed lots (receipt lines); a lot with none is left out. <paramref name="exceptPlanId"/> leaves one plan out.</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> ReservedBySeedLotAsync(IReadOnlyCollection<Guid> lotLineIds, Guid? exceptPlanId, CancellationToken ct);

    /// <summary>The code of each of these plans, in one query; an unknown id is left out.</summary>
    Task<IReadOnlyDictionary<Guid, string>> CodesAsync(IReadOnlyCollection<Guid> planIds, CancellationToken ct);

    /// <summary>The work-day plan of the harvest-plan line each of these lots was recorded from, in one query; a lot outside a plan is left out.</summary>
    Task<IReadOnlyDictionary<Guid, WorkDayPlanRef>> PlansOfHarvestLotsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken ct);

    void AddMember(WorkDayPlanMember member);
    void RemoveMember(WorkDayPlanMember member);
    void AddOutsider(PlanOutsiderHire hire);
    void RemoveOutsider(PlanOutsiderHire hire);
}
