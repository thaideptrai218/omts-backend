using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Harvest.Plans;

namespace OMTS.Api.Controllers;

/// <summary>
/// The harvest plans (Kế hoạch thu hoạch, KHT000001). A plan spans the rafts of its lines, of any zone. The filters need the right in some zone; the services check the zones of the lines. The Owner makes, changes,
/// assigns, completes and cancels a plan; a Zone Manager reads the plans assigned that have a line in its zones (never a Draft) and sees only those lines, receives the plan (Nhận), records lots from them with <c>POST /api/rafts/{raftId}/harvest-lots</c> (<c>harvestPlanLineId</c>) and leaves lanes out ("Không thu") and hands the plan over (Bàn giao) once every line is done. Flow: Draft, Assigned (Owner), Received (Zone Manager), Harvesting (first lot or lane left out), HandedOver (Zone Manager), Completed (Owner).
/// </summary>
[ApiController]
[Route("api/harvest-plans")]
[Authorize]
public sealed class HarvestPlansController(
    HarvestPlanService plans, HarvestPlanReadService reads, HarvestPlanLaneSkipService skips,
    HarvestPlanHandoverService handover, HarvestPlanJoinService joins) : ControllerBase
{
    /// <summary>The plans the caller may see, code descending, with filters and paging. A Zone Manager sees only the plans handed over with a line in its zones (and only those lines).</summary>
    [HttpGet]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanPage>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search([FromQuery] HarvestPlanListQuery query, CancellationToken cancellationToken) =>
        (await reads.SearchAsync(query, cancellationToken)).ToActionResult(Ok);

    /// <summary>The code the next plan would get (KHT000001); not reserved.</summary>
    [HttpGet("next-code")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanNextCode>(StatusCodes.Status200OK)]
    public async Task<IActionResult> NextCode(CancellationToken cancellationToken) => (await reads.NextCodeAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The rafts a plan can be made for (Owner): In Use, with an Open cultivation cycle and a lane that can be harvested, each with its zone, the product of its cycle and its lanes (Free, InAnotherPlan with the plan
    /// code, or Harvested). <c>zoneId</c> narrows it to one zone; without it every zone.
    /// </summary>
    [HttpGet("eligible-rafts")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<EligibleRafts>(StatusCodes.Status200OK)]
    public async Task<IActionResult> EligibleRafts([FromQuery] Guid? zoneId, CancellationToken cancellationToken) => (await reads.EligibleRaftsAsync(zoneId, cancellationToken)).ToActionResult(Ok);

    /// <summary>The plans Assigned, Received or Harvesting in the zones the caller harvests: what the harvest screen records from. Each carries its lines, lanes and the buttons the caller may press.</summary>
    [HttpGet("assigned")]
    [RequirePermission(PermissionFunctions.Harvests, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlansToHarvest>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Assigned(CancellationToken cancellationToken) => (await reads.InProgressAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>The form of a new plan made from an order (Owner): its pickup time and products with the cages worked out, and in <c>openPlans</c> the running plans the order can join instead. 409 MSG-GEN-09 when the order is Completed or Cancelled.</summary>
    [HttpGet("order-draft/{orderId:guid}")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanOrderDraft>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OrderDraft(Guid orderId, CancellationToken cancellationToken) => (await reads.OrderDraftAsync(orderId, cancellationToken)).ToActionResult(Ok);

    /// <summary>One plan with its lines (each lane Planned, Harvested or Skipped with the lot code), the orders it serves and the buttons the caller may press (<c>allowedActions</c>).</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) => (await reads.GetAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>The plan with this code (regardless of letter case): the link <c>?code=KHT000001</c> opens it.</summary>
    [HttpGet("by-code/{code}")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByCode(string code, CancellationToken cancellationToken) => (await reads.GetByCodeAsync(code, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Saves a Draft plan. 409 MSG-GEN-02 for a code taken (field Code); 409 MSG-PLAN-02 for a lane that waits in another open plan; 400 MSG-GEN-01 names every invalid field (a line is named "Line 2 lanes",
    /// the orders "Sales orders").
    /// </summary>
    [HttpPost]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(SaveHarvestPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.CreateAsync(request, cancellationToken)).ToActionResult(p => StatusCode(StatusCodes.Status201Created, p));

    /// <summary>
    /// Replaces the header, the orders and the lines of a plan that is not over (the row version is required; lines carry their <c>id</c>). After the hand-over a line that has its lot or a lane left out must come
    /// back unchanged (409 MSG-PLAN-03); other lines can change and lines can be added.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, SaveHarvestPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.UpdateAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// "Thu thêm trong chuyến này" (Owner): another order joins a plan that is not over. Body <c>{"salesOrderId","rowVersion","lines":[{"lineId","extraCages"}]}</c>: the order is linked and the extra whole cages are added to the
    /// expected cages of those lines (a line with none keeps none); nothing else of the plan changes and no crew moves. The person in charge of each line is told once the plan is confirmed. 409 MSG-PLAN-03 for a
    /// line with its lot or a lane left out (add a line by updating the plan, or make a new plan); 409 MSG-PLAN-08 for an order that already has a plan; 400 MSG-GEN-01 for an order that is not open, a line of another plan or
    /// farming a product the order does not ask; MSG06 when the plan changed since it was read (also when a lot was just recorded).
    /// </summary>
    [HttpPost("{id:guid}/orders")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> JoinOrder(Guid id, JoinHarvestPlanRequest request, CancellationToken cancellationToken) =>
        (await joins.JoinAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// "Chốt kế hoạch": confirms a Draft (status Assigned, "Đã chốt"); the Zone Managers of every zone of its lines (the Owners for a zone with none) are told (MSG-PLAN-05). Every raft needs an Open cycle. Confirming locks the crews: in one transaction every work-day plan of its lines
    /// that is Staffing or Ready is locked as <c>POST api/work-day-plans/{id}/lock</c> does (waiting invitations end, the team hears "Lịch đã chốt", the person in charge gets the work order); plans already Locked or running stay, and a line with no plan is left alone.
    /// A plan short of people answers 409 MSG-GEN-09 <c>CONFIRM_SHORT</c> with <c>plans</c> (<c>planId</c>, <c>planCode</c>, <c>raftCode</c>, <c>required</c>, <c>present</c>, <c>missing</c>) and nothing is saved, unless <c>confirmShort</c> is true;
    /// a plan that cannot be locked (its day has passed) refuses the whole confirmation. Body <c>{}</c>, <c>{"rowVersion"}</c> and/or <c>{"confirmShort": true}</c>. <c>assign</c> is the older name of the same route.
    /// </summary>
    [HttpPost("{id:guid}/confirm")]
    [HttpPost("{id:guid}/assign")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Confirm(Guid id, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        (await plans.ConfirmAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Gone: always 409 MSG-GEN-09 <c>HARVEST_PLAN_AUTOMATIC</c>. A confirmed plan records its lots at once.</summary>
    [HttpPost("{id:guid}/receive")]
    [RequirePermission(PermissionFunctions.Harvests, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Receive(Guid id, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        (await handover.ReceiveAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Gone: always 409 MSG-GEN-09 <c>HARVEST_PLAN_AUTOMATIC</c>. A plan completes by itself when every line is done.</summary>
    [HttpPost("{id:guid}/hand-over")]
    [RequirePermission(PermissionFunctions.Harvests, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> HandOver(Guid id, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        (await handover.HandOverAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Gone: always 409 MSG-GEN-09 <c>HARVEST_PLAN_AUTOMATIC</c>. A plan completes by itself when every line is done.</summary>
    [HttpPost("{id:guid}/finish")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Finish(Guid id, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        (await plans.FinishAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Cancels a plan that is not over and has no lot (Draft, Đã chốt, or Đang thu with only lanes left out), with a reason. 409 MSG-PLAN-04 once a lot exists.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(PermissionFunctions.HarvestPlans, PermissionAction.Delete, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(Guid id, CancelHarvestPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.CancelAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>"Không thu": leaves lanes of a line out with a reason (<c>laneNumbers</c>, <c>reason</c>); the Owners are told (MSG-PLAN-06). While the plan is Đã chốt or Harvesting and the line has no lot (409 MSG-PLAN-03).</summary>
    [HttpPost("{id:guid}/lines/{lineId:guid}/skip-lanes")]
    [RequirePermission(PermissionFunctions.Harvests, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SkipLanes(Guid id, Guid lineId, SkipHarvestPlanLanesRequest request, CancellationToken cancellationToken) =>
        (await skips.SkipAsync(id, lineId, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Puts lanes left out back (<c>laneNumbers</c>), for a mistake, while the line has no lot.</summary>
    [HttpPost("{id:guid}/lines/{lineId:guid}/unskip-lanes")]
    [RequirePermission(PermissionFunctions.Harvests, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<HarvestPlanView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UnskipLanes(Guid id, Guid lineId, SkipHarvestPlanLanesRequest request, CancellationToken cancellationToken) =>
        (await skips.UnskipAsync(id, lineId, request, cancellationToken)).ToActionResult(Ok);
}
