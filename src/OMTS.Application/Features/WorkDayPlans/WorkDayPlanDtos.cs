using OMTS.Application.Features.Authorization;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

public sealed record WorkDayPlanZoneRef(Guid Id, string Code, string Name);

public sealed record WorkDayPlanRaftRef(Guid Id, string Code);

public sealed record WorkDayPlanBatchRef(Guid Id, string Code);

/// <summary>The job type of a plan of kind Other (the shift rate of its people); also an option of the job types such a plan can use.</summary>
public sealed record WorkDayPlanJobTypeRef(Guid Id, string Name);

/// <summary>
/// The job type In Use that holds a kind of plan (Harvest, Nursery, Seeding): the people of a new plan of that kind are paid as it. <c>shiftRate</c> is its pay of one công today; it is left out for a caller who may not read pay
/// rates (only the Owner and whoever holds PAY_RULES View read them) and when the job type has no rate in force yet.
/// </summary>
public sealed record WorkDayFieldJobOption(WorkDayPlanKind Kind, Guid JobTypeId, string Name, decimal? ShiftRate);

/// <summary>The seed lot (receipt line) a nursery Start plan takes its seed from: <c>code</c> is the lot code (PN000123-1), <c>name</c> the seed item.</summary>
public sealed record WorkDayPlanSeedLotRef(Guid Id, string Code, string? Name);

/// <summary>The work shift of a plan; <c>startsNextDay</c>: the shift ends the next day.</summary>
public sealed record WorkDayPlanShiftRef(Guid Id, string Name, TimeOnly Start, TimeOnly End, int BreakMinutes, TimeOnly CheckInFrom, TimeOnly CheckInTo);

/// <summary>The kind of oyster (product) of a plan: the kind of the source batch of a seeding plan, of the seed lot of a nursery Start plan, or of the batch a nursery Care or Complete plan works on.</summary>
public sealed record WorkDayPlanProductRef(Guid Id, string Name);

/// <summary>The line of a harvest plan (KHT) a harvest plan was made with.</summary>
public sealed record WorkDayPlanHarvestRef(Guid HarvestPlanId, string HarvestPlanCode, Guid LineId, int LineNumber);

/// <summary>The purchase request a harvest plan was made for on its own (owner decision of 29/11/2026), with the cages agreed.</summary>
public sealed record WorkDayPlanPurchaseRef(Guid Id, string Code, string CustomerName, string ProductName, int Cages, DateOnly PickupDate);

/// <summary>The record a seeding or nursery plan produced: <c>kind</c> is <c>SeedingRecord</c> (with its <c>cycleId</c>) or <c>NurseryBatch</c> (with its <c>code</c>). Only the detail carries it.</summary>
public sealed record WorkDayPlanRecordRef(string Kind, Guid Id, string? Code, Guid? CycleId);

public sealed record WorkDayPlanAccountRef(Guid Id, string Name);

/// <summary>
/// The numbers of a plan: <c>present</c> = <c>confirmed</c> + <c>outsiders</c>; <c>missing</c> is what is still needed (0 when full); <c>invited</c> are the invitations still waiting. <c>warning</c> is "Thiếu n người" while an
/// open plan is short: a warning only, nothing is blocked by it.
/// </summary>
public sealed record WorkDayPlanStaffingView(int Required, int Confirmed, int Outsiders, int Present, int Missing, int Invited, bool Full, string? Warning = null);

/// <summary>What the caller may do with the plan now.</summary>
/// <param name="CanTakeAttendance">The caller shows the attendance codes and records times by hand: the person in charge or the Owner, on the day of a plan that is locked or in progress.</param>
/// <param name="CanLock">The caller may "Chốt lịch": the person in charge or the Owner, on a plan that is Staffing or Ready, on or before its day.</param>
/// <param name="CanUnlock">The caller may "Mở lại lịch": the same callers, on a locked plan.</param>
public sealed record WorkDayPlanAllowed(
    bool CanEdit, bool CanCancel, bool CanComplete, bool CanStaff, bool CanSetRequiredPeople, bool CanPayOutsiders, bool CanTakeAttendance = false, bool CanLock = false, bool CanUnlock = false);

/// <summary>
/// One person of a plan. <c>hasAccount</c>: the employee has an account and could answer in the Mini App; <c>zaloLinked</c>: that account is linked to Zalo (an invitation reaches the person by ZNS and the Mini App);
/// <c>assignmentId</c>: the work assignment a confirmed member has. <c>checkInAt</c> and
/// <c>checkOutAt</c>: the times recorded for the person on the day of the plan, scanned or by hand, with how (<c>checkInMethod</c>, <c>checkOutMethod</c>). <c>checkInEvidence</c> and <c>checkOutEvidence</c>: the scan behind a time (distance, where the session got its position, device, who opened it); <c>suspicious</c>: a scan of the person for this plan was refused (<c>refusedScans</c>).
/// </summary>
public sealed record WorkDayMemberView(
    Guid Id, Guid EmployeeId, string? Code, string Name, string? PhoneNumber, WorkDayMemberState State, DateTimeOffset InvitedAt, DateTimeOffset? Deadline,
    DateTimeOffset? RespondedAt, string? Reason, string? ConfirmedBy, bool HasAccount, Guid? AssignmentId, string RowVersion,
    DateTimeOffset? CheckInAt = null, DateTimeOffset? CheckOutAt = null, AttendanceMethod? CheckInMethod = null, AttendanceMethod? CheckOutMethod = null, bool ZaloLinked = false,
    AttendanceEvidence? CheckInEvidence = null, AttendanceEvidence? CheckOutEvidence = null, bool Suspicious = false, IReadOnlyList<RefusedScanView>? RefusedScans = null);

/// <summary>People hired outside the system for the day. <c>cashVoucherId</c> and <c>cashVoucherCode</c> are set once the line is paid.</summary>
public sealed record PlanOutsiderHireView(
    Guid Id, int People, decimal RatePerSession, decimal Amount, string? PayeeName, string? Note, bool Paid, Guid? CashVoucherId, string? CashVoucherCode,
    DateTimeOffset? PaidAt, string? PaidBy, string RowVersion);

/// <summary>The outsider lines to list: <c>paid</c> (both when left out), the plan days <c>from</c> and <c>to</c> (any when left out) and the zones <c>zoneIds</c> (every zone when none).</summary>
public sealed record OutsiderHireListQuery(bool? Paid = null, DateOnly? From = null, DateOnly? To = null, Guid[]? ZoneIds = null);

/// <summary>An outsider line with its plan, for the list of lines to pay: the plan (code, kind, day, raft or zone), the people, rate, amount and payee, and the voucher once paid.</summary>
public sealed record OutsiderHireListItem(
    Guid Id, Guid PlanId, string PlanCode, WorkDayPlanKind Kind, WorkDayPlanStatus PlanStatus, DateOnly WorkDate, WorkDayPlanZoneRef Zone, WorkDayPlanRaftRef? Raft,
    int People, decimal RatePerSession, decimal Amount, string? PayeeName, string? Note, bool Paid, Guid? CashVoucherId, string? CashVoucherCode, DateTimeOffset? PaidAt, string? PaidBy, string RowVersion);

/// <summary>A work-day plan. <c>members</c> and <c>outsiders</c> are filled by the detail routes and null in lists.</summary>
public sealed record WorkDayPlanItem(
    Guid Id,
    string Code,
    WorkDayPlanKind Kind,
    WorkDayPlanStatus Status,
    DateOnly WorkDate,
    DateTimeOffset? StartsAt,
    DateTimeOffset? ExpectedEndAt,
    WorkDayPlanZoneRef Zone,
    WorkDayPlanRaftRef? Raft,
    WorkDayPlanBatchRef? NurseryBatch,
    WorkDayPlanHarvestRef? HarvestPlan,
    WorkDayPlanAccountRef Responsible,
    string CreatedBy,
    int RequiredPeople,
    WorkDayPlanStaffingView Staffing,
    string? Note,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt,
    string? CancelReason,
    WorkDayPlanAllowed Allowed,
    DateTimeOffset CreatedAt,
    string RowVersion,
    IReadOnlyList<WorkDayMemberView>? Members = null,
    IReadOnlyList<PlanOutsiderHireView>? Outsiders = null,
    WorkDayPlanRecordRef? Record = null,
    WorkDayPlanBatchRef? SourceNurseryBatch = null,
    decimal? ExpectedQuantity = null,
    NurseryPlanAction? NurseryAction = null,
    WorkDayPlanSeedLotRef? SourceSeedLot = null,
    WorkDayPlanProductRef? Product = null,
    bool AllowManualComplete = false,
    WorkDayPlanJobTypeRef? JobType = null,
    WorkDayPlanPurchaseRef? PurchaseRequest = null,
    WorkDayPlanShiftRef? WorkShift = null);

/// <summary>The plans of the days asked for. At most 62 days; <c>zoneIds</c> are the zones of the header filter (repeat the parameter, at most 200; empty = every zone the caller sees).</summary>
public sealed record WorkDayPlanListQuery(DateOnly From, DateOnly To, Guid[]? ZoneIds = null, WorkDayPlanKind? Kind = null, WorkDayPlanStatus? Status = null);

/// <summary>The plans of one day for the "invite into a plan" picker; <c>zoneIds</c> as in the list.</summary>
public sealed record WorkDayPlanDayQuery(DateOnly Date, Guid[]? ZoneIds = null);

/// <summary>
/// Create (POST) and update (PUT) of a Nursery or Seeding plan. A Seeding plan needs <c>raftId</c>; a Nursery plan needs <c>zoneId</c> (and may name the running <c>nurseryBatchId</c> of that zone for a care day).
/// <c>kind</c> and the place cannot change on update. A harvest plan is made with its line of a harvest plan; on update only <c>expectedEndAt</c>, <c>requiredPeople</c>, <c>note</c> and the person in charge change.
/// <c>clientOperationId</c> makes a repeated create one plan. <c>code</c> empty = the next KNL number on create, the stored one on update.
/// A Seeding plan made now needs <c>sourceNurseryBatchId</c> (a ready batch of the zone of the raft) and <c>expectedQuantity</c> (pieces, more than 0, within what the batch has left after the other open plans); both must be left out for a Nursery plan.
/// An older Seeding plan that has neither may be saved without them.
/// A plan of kind Other needs <c>jobTypeId</c> (a job type In Use that is not Thu hoạch, Ươm or Treo giống) and <c>zoneId</c>; <c>raftId</c> is optional (a raft In Use of that zone); it sends no batch, lot or quantity. <c>jobTypeId</c> is sent for no other kind.
/// <c>workShiftId</c> optionally names an active work shift that applies to the zone: <c>startsAt</c> and <c>expectedEndAt</c> left out then come from the shift (its end is the next day when it runs overnight), the break of the shift is taken off the worked time and a check-in by the plan code is accepted only in its check-in window.
/// A Nursery plan needs <c>nurseryAction</c>: Start needs <c>sourceSeedLotId</c> and <c>expectedQuantity</c> (and no batch), Care and Complete need <c>nurseryBatchId</c> of a Nursing batch of the zone (and neither source nor quantity).
/// </summary>
public sealed record SaveWorkDayPlanRequest(
    WorkDayPlanKind? Kind,
    string? Code,
    DateOnly? WorkDate,
    DateTimeOffset? StartsAt,
    DateTimeOffset? ExpectedEndAt,
    Guid? ZoneId,
    Guid? RaftId,
    Guid? NurseryBatchId,
    Guid? ResponsibleAccountId,
    int? RequiredPeople,
    string? Note,
    Guid? ClientOperationId,
    string? RowVersion,
    Guid? SourceNurseryBatchId = null,
    decimal? ExpectedQuantity = null,
    NurseryPlanAction? NurseryAction = null,
    Guid? SourceSeedLotId = null,
    Guid? JobTypeId = null,
    Guid? PurchaseRequestId = null,
    Guid? WorkShiftId = null);

public sealed record CancelWorkDayPlanRequest(string? Reason, string? RowVersion);

public sealed record CompleteWorkDayPlanRequest(string? RowVersion);

/// <summary>Invite employees to the plan; <c>deadlineMinutes</c> is 15, 30 (default) or 60.</summary>
public sealed record InviteWorkDayPlanRequest(IReadOnlyList<Guid>? EmployeeIds, int? DeadlineMinutes);

/// <summary>Confirm for the person; the reason is required. <c>moveExisting</c> answers MSG-LABOR-06 (the person is moved from another raft or plan that day).</summary>
public sealed record ConfirmWorkDayMemberRequest(string? Reason, bool MoveExisting = false);

public sealed record RemoveWorkDayMemberRequest(string? Reason);

/// <summary>Confirm for an employee who may not be on the plan yet (no invitation and no invitation notice): the reason is required. <c>moveExisting</c> answers MSG-LABOR-06.</summary>
public sealed record ConfirmWorkDayEmployeeRequest(Guid? EmployeeId, string? Reason, bool MoveExisting = false);

/// <summary>"Chốt lịch": <c>confirmShort</c> true locks a plan that is still short of people (without it the answer is the question CONFIRM_SHORT).</summary>
public sealed record LockWorkDayPlanRequest(bool ConfirmShort = false, string? RowVersion = null);

/// <summary>"Mở lại lịch".</summary>
public sealed record UnlockWorkDayPlanRequest(string? RowVersion = null);

/// <summary>The invited employee answers: <c>accept</c> true takes the work, false declines it with an optional <c>reason</c> (at most 500 characters).</summary>
public sealed record AnswerWorkDayInvitationRequest(bool? Accept, string? Reason);

/// <summary>
/// An invitation of the caller's employee profile to a work-day plan, as the employee reads it: the plan (its work, place, day, times and person in charge) and the invitation (<c>state</c>, <c>deadline</c>, the
/// answer). <c>canAnswer</c>: the invitation is still waiting, the plan is open and short of people, the deadline and the day have not passed.
/// </summary>
public sealed record MyWorkDayInvitation(
    Guid PlanId, string PlanCode, WorkDayPlanKind Kind, WorkDayPlanJobTypeRef? JobType, WorkDayPlanStatus PlanStatus, DateOnly WorkDate, DateTimeOffset? StartsAt, DateTimeOffset? ExpectedEndAt,
    WorkDayPlanZoneRef Zone, WorkDayPlanRaftRef? Raft, WorkDayPlanAccountRef Responsible, string? Note,
    WorkDayMemberState State, DateTimeOffset InvitedAt, DateTimeOffset? Deadline, DateTimeOffset? RespondedAt, string? Reason, bool CanAnswer);

public sealed record SetWorkDayRequiredPeopleRequest(int? RequiredPeople, string? RowVersion);

public sealed record SaveOutsiderHireRequest(int? People, decimal? RatePerSession, string? PayeeName, string? Note, string? RowVersion = null);

/// <summary>Pay an outsider line: <c>method</c> Cash or BankTransfer (<c>cashAccountId</c> for a bank transfer), <c>paidAt</c> not in the future (default now), <c>paidById</c> an Owner or staff account (default the caller). Only the Owner may send <c>paidAt</c> and <c>paidById</c>; from any other account they are ignored.</summary>
public sealed record PayOutsiderHireRequest(DateTimeOffset? PaidAt, PaymentMethod? Method, Guid? CashAccountId = null, Guid? PaidById = null, string? Note = null) : IStampedRequest<PayOutsiderHireRequest>
{
    /// <summary>What an account other than the Owner sends: no payer and no time, so the payment is the caller's at the time now.</summary>
    public PayOutsiderHireRequest WithoutStamp(DateTimeOffset now) => this with { PaidAt = null, PaidById = null };
}

/// <summary>The people the person in charge can be for a place: the Owner and the Zone Managers of the zone.</summary>
public sealed record WorkDayPlanResponsible(Guid AccountId, string Name, bool IsCaller);

/// <summary>What a day looks like for the employees asked about, for the warnings of the picker (never a block).</summary>
public sealed record WorkDayAvailabilityRow(Guid EmployeeId, bool OnLeave, bool CheckedIn, Guid? PlanId, string? Place);

/// <summary>A plan of a harvest plan that is short of people (the answer CONFIRM_SHORT of "Chốt kế hoạch"): <c>missing</c> is <c>required</c> less <c>present</c>.</summary>
public sealed record ShortWorkDayPlan(Guid PlanId, string PlanCode, string? RaftCode, int Required, int Present, int Missing);

/// <summary>
/// One raft of the zone for a Seeding plan: <c>canSeed</c>, and when it cannot, <c>reasonCode</c> (NO_SEED_LOT or NO_FREE_LANE) with the sentence the screen shows. <c>cycleProductId</c> and <c>cycleProductName</c> are the
/// kind of oyster the raft's open cycle farms: a plan on this raft takes only a batch of that kind (409 BATCH_OTHER_KIND otherwise). Both are null when the raft has no open cycle (any batch of the zone fits and the first
/// seeding opens a cycle of its kind) or its cycle has no kind yet.
/// </summary>
public sealed record WorkDayPlanSeedingRaft(Guid Id, string Code, bool CanSeed, string? ReasonCode, string? Reason, Guid? CycleProductId = null, string? CycleProductName = null);

/// <summary>
/// A ready nursery batch of the zone with seed left to plan from: <c>piecesLeft</c> is what its pool still holds, <c>reservedByPlans</c> what the open Seeding plans already expect from it and <c>available</c> the difference
/// (never below 0), the most another plan can ask for. <c>kindProductId</c> and <c>kindName</c> are the kind of oyster of its seed (null when the seed item sells as no product).
/// </summary>
public sealed record WorkDayPlanSeedingBatch(Guid Id, string Code, DateOnly? ReadyOn, decimal PiecesLeft, decimal ReservedByPlans, decimal Available, Guid? KindProductId = null, string? KindName = null);

/// <summary>A seed lot in stock a nursery Start plan can take from: <c>onHand</c> is the stock, <c>reservedByPlans</c> what the other open Start plans expect from it and <c>available</c> the difference (never below 0).</summary>
public sealed record WorkDayPlanSeedLotOption(
    Guid Id, string Code, string? ItemName, string? SupplierName, string Unit, Guid? ProductId, string? ProductName, decimal OnHand, decimal ReservedByPlans, decimal Available);

/// <summary>The seed lots to start a nursery batch from in the zone; <c>planId</c> is the plan being edited: what it reserves is not counted against it.</summary>
public sealed record WorkDayPlanSeedLotOptionsQuery(Guid ZoneId, Guid? PlanId = null);

/// <summary>What a Seeding plan in the zone can be made for: whether the zone has seed to hang at all (<c>hasSeedLots</c>), each raft In Use with whether a session can be recorded on it, and the ready nursery batches to take the seed from.</summary>
public sealed record WorkDayPlanSeedingOptions(Guid ZoneId, bool HasSeedLots, IReadOnlyList<WorkDayPlanSeedingRaft> Rafts, IReadOnlyList<WorkDayPlanSeedingBatch> Batches);

/// <summary>The seeding options of a zone; <c>date</c> is the day of the plan (the lanes are read as of that day, never later than today). <c>planId</c> is the plan being edited: what it reserves is not counted against it.</summary>
public sealed record WorkDayPlanSeedingOptionsQuery(Guid ZoneId, DateOnly? Date = null, Guid? PlanId = null);
