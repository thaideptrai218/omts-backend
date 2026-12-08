using OMTS.Application.Features.WaterQuality.Dtos;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>What a caller may press on a plan; see <see cref="HarvestPlanRules.AllowedActions"/>.</summary>
public enum HarvestPlanAction
{
    Edit,
    /// <summary>Older name of the confirmation; no longer given.</summary>
    Assign,
    /// <summary>No longer given: a plan completes by itself.</summary>
    Finish,
    Cancel,
    Harvest,
    SkipLane,
    /// <summary>No longer given: a confirmed plan records its lots at once.</summary>
    Receive,
    /// <summary>No longer given: a plan completes by itself.</summary>
    HandOver,
    /// <summary>"Chốt kế hoạch": a Draft whose every line has its people becomes Đã chốt.</summary>
    Confirm,
}

/// <summary>A lane of a plan line: still to harvest, in the line's lot, or left out ("Không thu").</summary>
public enum HarvestPlanLaneState
{
    Planned,
    Harvested,
    Skipped,
}

/// <summary>A line of a plan: still open, done with its lot, or done because every lane is left out.</summary>
public enum HarvestPlanLineState
{
    Open,
    Harvested,
    Skipped,
}

public sealed record HarvestPlanZoneView(Guid Id, string Code, string Name);

public sealed record HarvestPlanProductView(Guid Id, string Code, string Name, decimal? SizeMinCm = null, decimal? SizeMaxCm = null);

public sealed record HarvestPlanCustomerView(Guid Id, string Code, string Name);

/// <summary>An order the plan serves. <paramref name="UnacceptedRequestCode"/> is the purchase request behind it that is not accepted yet: the plan cannot be confirmed until it is.</summary>
public sealed record HarvestPlanOrderView(Guid Id, string Code, int StatusId, string Status, HarvestPlanCustomerView? Customer, string? UnacceptedRequestCode = null);

/// <summary>
/// "Cân và giao hàng": one order of the plan with what was weighed and invoiced for it. <paramref name="OrderedKg"/> is the quantity of its lines times the kg of their unit; <paramref name="WeighedKg"/> the kg of the completed
/// sheets of the order on the lots of this plan; <paramref name="Sheets"/> those sheets (in the zones the caller sees), whatever their stage; <paramref name="InvoiceCodes"/> the invoices that stand on them;
/// <paramref name="CanInvoice"/> a sheet is ready for the invoice of the order now and the order is open. <paramref name="InPlan"/> is false for an order that is not linked to the plan but has a sheet on one of its lots.
/// </summary>
public sealed record HarvestPlanOrderOverview(
    Guid OrderId, string OrderCode, int StatusId, string Status, HarvestPlanCustomerView? Customer, bool InPlan, decimal OrderedKg, decimal WeighedKg,
    IReadOnlyList<OrderSheetView> Sheets, IReadOnlyList<string> InvoiceCodes, bool CanInvoice);

/// <summary>A lane of a line. <paramref name="LotCode"/> is the lot the lane is in when it is Harvested.</summary>
public sealed record HarvestPlanLaneView(
    Guid LaneId, int LaneNumber, HarvestPlanLaneState State, string? LotCode, DateTimeOffset? SkippedAt, AccountRef? SkippedBy, string? SkipReason);

/// <summary>The lot recorded from a line; <paramref name="WeighedKg"/> is null until the lot is weighed.</summary>
public sealed record HarvestPlanLotView(Guid Id, string LotCode, decimal CageCount, decimal EstimatedKg, DateTimeOffset HarvestedAt, decimal? WeighedKg = null);

/// <summary>A line of a plan with its lanes; <paramref name="Zone"/> is the zone of its raft; <paramref name="ExpectedProduct"/> the product of the raft's cultivation cycle. <paramref name="CanHarvest"/>: a lot can be recorded from it now, and lanes left out (the caller still needs HARVESTS Create). <paramref name="Locked"/>: it has a lot or a lane left out, so the Owner cannot change it. <paramref name="ExpectedHarvestDate"/>: the first day the oysters of the raft's Open cycle are mature (start plus the seed's maturity days), null when unknown; it only lets the screen WARN before an early harvest, never a refusal (HARV-01).</summary>
public sealed record HarvestPlanLineView(
    Guid Id,
    int LineNumber,
    Guid RaftId,
    string RaftCode,
    HarvestPlanZoneView Zone,
    HarvestPlanProductView? ExpectedProduct,
    decimal? ExpectedCageCount,
    string? Note,
    HarvestPlanLineState State,
    HarvestPlanLotView? Lot,
    IReadOnlyList<HarvestPlanLaneView> Lanes,
    bool CanHarvest,
    bool Locked,
    DateOnly? ExpectedHarvestDate = null,
    HarvestLineWorkPlanView? WorkPlan = null);

/// <summary>
/// The work-day plan (Kế hoạch ngày làm) of the people who harvest a line: its id and code, its status (<c>Staffing</c> "Chưa đủ người", <c>Ready</c> "Đủ người", <c>Locked</c> "Đã chốt", <c>InProgress</c>, <c>Completed</c>, <c>Cancelled</c>), the people needed
/// and present (confirmed members plus people hired outside) and how many are missing.
/// </summary>
/// <summary>The people of a harvest plan against the people needed, summed over the work-day plans of its lines; <c>Ready</c> false means a raft is short of people. <c>External</c> is the people hired outside.</summary>
public sealed record HarvestPlanStaffingSummary(int? RequiredPeople, int Confirmed, int Invited, int Declined, int External, int Missing, bool Ready);

public sealed record HarvestLineWorkPlanView(Guid Id, string Code, OMTS.Domain.Enums.WorkDayPlanStatus Status, int RequiredPeople, int Present, int Missing, bool Full, AccountRef? Responsible = null);

/// <summary>How far the plan is: lines done of all lines, and the lanes harvested, left out and still planned.</summary>
public sealed record HarvestPlanProgressView(int Lines, int LinesDone, int Lanes, int LanesHarvested, int LanesSkipped);

/// <param name="Executor">Who harvests the plan, chosen when it is assigned: <c>ZoneManager</c> (the default; also for a Draft) or <c>Owner</c> (no reception or hand-over; Zone Managers do not see it).</param>
/// <param name="Staffing">The people of the plan's lines against the people needed, summed over the work-day plans of the lines (<c>requiredPeople</c>, <c>confirmed</c>, <c>invited</c>, <c>declined</c>, <c>external</c> = people hired outside, <c>missing</c>, <c>ready</c>); <c>ready</c> false means a raft is short of people and the plan cannot be handed out.</param>
/// <param name="OrderOverview">One row per order of the plan, and per other order that has a weighing sheet on a lot of the plan, by order code: ordered kg, weighed kg, sheets and invoices (see <see cref="HarvestPlanOrderOverview"/>).</param>
/// <param name="Zones">The zones of the lines the caller sees, by code. A Zone Manager gets only the lines (and so the zones and the progress) of its own zones.</param>
public sealed record HarvestPlanView(
    Guid Id,
    string Code,
    int StatusId,
    string Status,
    HarvestPlanExecutor Executor,
    IReadOnlyList<HarvestPlanZoneView> Zones,
    DateTimeOffset PlannedAt,
    string? Note,
    AccountRef? CreatedBy,
    DateTimeOffset? AssignedAt,
    AccountRef? AssignedBy,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? CancelledAt,
    AccountRef? CancelledBy,
    string? CancelReason,
    IReadOnlyList<HarvestPlanLineView> Lines,
    IReadOnlyList<HarvestPlanOrderView> Orders,
    IReadOnlyList<HarvestPlanOrderOverview> OrderOverview,
    HarvestPlanProgressView Progress,
    IReadOnlyList<HarvestPlanAction> AllowedActions,
    DateTimeOffset CreatedAt,
    string RowVersion,
    HarvestPlanStaffingSummary? Staffing = null);

/// <summary>A row of the plan list.</summary>
public sealed record HarvestPlanListItem(
    Guid Id,
    string Code,
    int StatusId,
    string Status,
    HarvestPlanExecutor Executor,
    IReadOnlyList<HarvestPlanZoneView> Zones,
    DateTimeOffset PlannedAt,
    string? Note,
    IReadOnlyList<string> RaftCodes,
    IReadOnlyList<HarvestPlanOrderView> Orders,
    HarvestPlanProgressView Progress,
    string? CreatedBy,
    string RowVersion,
    decimal? ExpectedCageCount = null,
    HarvestPlanStaffingSummary? Staffing = null);

public sealed record HarvestPlanPage(IReadOnlyList<HarvestPlanListItem> Items, int Page, int PageSize, int Total);

/// <summary>The list query. A Zone Manager sees only the plans handed over that have a line in one of its zones.</summary>
/// <param name="Search">Text in the plan code, a raft code of a line, or the code of an order the plan serves.</param>
/// <param name="StatusIds">Only these statuses (repeat the parameter); every status when empty.</param>
/// <param name="From">The first planned day, included.</param>
/// <param name="To">The last planned day, included.</param>
/// <param name="ZoneId">Only the plans with a line (a raft) in this zone.</param>
/// <param name="ZoneIds">Only the plans with a line in one of these zones (repeat the parameter), together with <paramref name="ZoneId"/>; a zone the caller may not read is left out, at most 200.</param>
public sealed record HarvestPlanListQuery(
    string? Search = null,
    IReadOnlyList<int>? StatusIds = null,
    DateOnly? From = null,
    DateOnly? To = null,
    Guid? ZoneId = null,
    Guid? SalesOrderId = null,
    int Page = 1,
    int PageSize = 20,
    Guid[]? ZoneIds = null);

public sealed record HarvestPlanNextCode(string Code);

/// <summary>A line of a saved plan as sent: a raft of any zone, its lanes and the cages expected (the product is that of the raft's cultivation cycle; an <c>expectedProductId</c> sent is ignored). <paramref name="Id"/> names a line of the plan being updated; without it the line is new.</summary>
/// <param name="LaneNumbers">The lanes to harvest, each given once; at least one.</param>
/// <param name="RequiredPeople">The people the work of this line needs (1 to 500); it goes to the work-day plan of the line. Empty: a new line starts with 1, a line kept keeps its number.</param>
/// <param name="ResponsibleAccountId">The person in charge of the line's work-day plan: an Owner or a Zone Manager of the raft's zone. Empty: a new line starts with the Zone Manager of the zone (the Owner when it has none), a line kept keeps its person.</param>
public sealed record SaveHarvestPlanLineRequest(Guid? Id, Guid? RaftId, IReadOnlyList<int>? LaneNumbers, decimal? ExpectedCageCount, string? Note, int? RequiredPeople = null, Guid? ResponsibleAccountId = null);

/// <summary>Create (POST) and update (PUT) of a plan, which spans the rafts of its lines whatever their zones (a <c>zoneId</c> sent is ignored); an update replaces the header, the orders and the lines.</summary>
/// <param name="Code">1-30 letters, digits and . _ -; empty = the next KHT on create, the stored one on update.</param>
/// <param name="PlannedAt">When the harvest is planned; any time.</param>
/// <param name="SalesOrderIds">The orders the plan serves (open ones may be newly linked); none is fine.</param>
/// <param name="RowVersion">Required on update.</param>
public sealed record SaveHarvestPlanRequest(
    string? Code, DateTimeOffset? PlannedAt, string? Note, IReadOnlyList<Guid>? SalesOrderIds, IReadOnlyList<SaveHarvestPlanLineRequest>? Lines, string? RowVersion);

/// <summary>Assign, receive, hand over or finish a plan; the row version is checked when sent.</summary>
/// <param name="Executor">Only for <c>assign</c>: who harvests the plan, <c>ZoneManager</c> (default) or <c>Owner</c>; any other value is 400 MSG-GEN-01 <c>Executor</c>. Ignored by the other actions.</param>
/// <param name="ConfirmShort">"Chốt kế hoạch" locks the work-day plans of the lines; true goes on when some of them are still short of people (without it the answer is the question CONFIRM_SHORT).</param>
public sealed record HarvestPlanActionRequest(string? RowVersion, HarvestPlanExecutor? Executor = null, bool ConfirmShort = false);

public sealed record CancelHarvestPlanRequest(string? Reason, string? RowVersion);

/// <summary>Lanes of a line a Zone Manager will not harvest ("Không thu"), or puts back.</summary>
/// <param name="LaneNumbers">Lanes of the line.</param>
/// <param name="Reason">Required when leaving lanes out (at most 500 characters); ignored when putting back.</param>
public sealed record SkipHarvestPlanLanesRequest(IReadOnlyList<int>? LaneNumbers, string? Reason);

/// <param name="Warnings">What the person should know though it was saved: after "Chốt kế hoạch" with confirmShort, the rafts whose work-day plan is still short of people (the plan is confirmed and the crews locked anyway).</param>
public sealed record HarvestPlanSaved(HarvestPlanView Plan, string Message, string MessageCode, IReadOnlyList<string>? Warnings = null);

/// <summary>The plans a Zone Manager (or the Owner) can record harvests from now: Assigned or Harvesting, in the zones the caller harvests.</summary>
public sealed record HarvestPlansToHarvest(IReadOnlyList<HarvestPlanView> Plans);

/// <summary>A product of the order with the cages worked out for the plan: the cages of a Lồng line, or the kg of the line over the kg of one Lồng of the product (rounded up); null when the product has no Lồng unit.</summary>
public sealed record HarvestPlanDraftProduct(
    Guid ProductId, string ProductCode, string ProductName, Guid UnitId, string UnitCode, string UnitName, decimal Quantity, decimal? ExpectedCageCount);

/// <summary>
/// The form of a new plan made from an order: its pickup time as the planned time, and its products. The lines (rafts and lanes, of any zone) are for the Owner to choose. <paramref name="OpenPlans"/>: the confirmed or
/// harvesting plans the order can join instead (<c>POST api/harvest-plans/{id}/orders</c>); empty when there is none or the order already has a plan.
/// </summary>
public sealed record HarvestPlanOrderDraft(
    HarvestPlanOrderView SalesOrder, DateTimeOffset? PlannedAt, IReadOnlyList<HarvestPlanDraftProduct> Products, IReadOnlyList<SaveHarvestPlanLineRequest> Lines,
    IReadOnlyList<HarvestPlanOpenPlan>? OpenPlans = null);

/// <summary>Where a lane stands for a new plan: free to plan, waiting in another open plan, or already harvested in the cycle.</summary>
public enum EligibleLaneState
{
    Free,
    InAnotherPlan,
    Harvested,
}

/// <param name="PlanCode">The open plan the lane waits in when <paramref name="State"/> is InAnotherPlan.</param>
public sealed record EligibleLaneView(Guid LaneId, int LaneNumber, EligibleLaneState State, string? PlanCode);

/// <summary>
/// A raft with an Open cultivation cycle and at least one lane that can be harvested; <paramref name="Product"/> is what its cycle farms (null when it has not harvested with products yet).
/// <paramref name="CycleStartDate"/> is when the cycle started, <paramref name="MaturityDays"/> the days its seed needs to mature (null when no seed item gives them) and <paramref name="ExpectedHarvestDate"/> the first day it can be harvested
/// (start date plus the days; null without them); worked out at read time.
/// </summary>
public sealed record EligibleRaftView(
    Guid RaftId, string RaftCode, HarvestPlanZoneView Zone, HarvestPlanProductView? Product, IReadOnlyList<EligibleLaneView> Lanes,
    DateOnly? CycleStartDate = null, int? MaturityDays = null, DateOnly? ExpectedHarvestDate = null);

/// <summary>The rafts a plan can be made for, by zone code and raft code.</summary>
public sealed record EligibleRafts(IReadOnlyList<EligibleRaftView> Rafts);
