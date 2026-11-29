using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.AccessManagement.Dtos;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Application.Features.Sales.Requests;
using OMTS.Application.Features.Sales.Requests.Dtos;

namespace OMTS.Api.Controllers;

/// <summary>
/// SALE-03 (SCR-SALE-02): the Owner responds; Zone Managers only view, every request, since requests have no zone (§I.4.4 R,
/// PM 03/11). The Accountant has no right here. Before accepting, the Owner or the planner of the work day plan asks staff for
/// the shifts (decision of 31/10/2026).
/// </summary>
[ApiController]
[Route("api/purchase-requests")]
[Authorize]
public sealed class PurchaseRequestsController(
    PurchaseRequestReadService reads,
    PurchaseRequestResponseService responses,
    CooperativePurchaseRequestService recorded,
    PurchaseStaffingService staffing) : ControllerBase
{
    /// <summary>Those still to be answered first, then newest first. <c>customerId</c> gives the requests of a profile (SALE-04.1).</summary>
    [HttpGet]
    [RequirePermission(PermissionFunctions.PurchaseRequests, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<Paged<PurchaseRequestView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(int? statusId, Guid? customerId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default) =>
        Ok(await reads.SearchAsync(statusId, customerId, page, pageSize, cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionFunctions.PurchaseRequests, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<PurchaseRequestView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        (await reads.GetAsync(id, cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/accept")]
    [RequireCooperativeOwner]
    [ProducesResponseType<PurchaseRequestView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Accept(Guid id, AcceptPurchaseRequest request, CancellationToken cancellationToken) =>
        (await responses.AcceptAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/decline")]
    [RequireCooperativeOwner]
    [ProducesResponseType<PurchaseRequestView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Decline(Guid id, DeclinePurchaseRequest request, CancellationToken cancellationToken) =>
        (await responses.DeclineAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The Owner proposes other terms before planning the harvest (owner decision of 29/11/2026): <c>cages</c> (at most those asked),
    /// <c>pricePerCage</c> (whole VND), optional <c>note</c>, <c>rowVersion</c>. The request then waits for the trader's agreement.
    /// </summary>
    /// <summary>
    /// The Owner records a request for a customer who orders by phone or in person (OMTS-223): <c>customerId</c>, the entries a trader sends
    /// and the price per cage agreed. 201 for a new request; 200 when a retry with the same <c>clientOperationId</c> answers the request already saved.
    /// </summary>
    [HttpPost]
    [RequireCooperativeOwner]
    [ProducesResponseType<PurchaseRequestRecorded>(StatusCodes.Status201Created)]
    [ProducesResponseType<PurchaseRequestRecorded>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Place(PlaceCustomerPurchaseRequest request, CancellationToken cancellationToken) =>
        (await recorded.PlaceAsync(request, cancellationToken)).ToActionResult(r => r.Replayed ? Ok(r) : StatusCode(StatusCodes.Status201Created, r));

    /// <summary>The Owner cancels a request the Owner recorded, with a reason: the customer called it off. Body: <c>reason</c>, <c>rowVersion</c>.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequireCooperativeOwner]
    [ProducesResponseType<PurchaseRequestView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(Guid id, CancelPurchaseRequest request, CancellationToken cancellationToken) =>
        (await recorded.CancelAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/propose")]
    [RequireCooperativeOwner]
    [ProducesResponseType<PurchaseRequestView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Propose(Guid id, ProposePurchaseRequest request, CancellationToken cancellationToken) =>
        (await responses.ProposeAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>The staff that can be asked for a shift on <c>day</c>, each with the reason it cannot when it cannot.</summary>
    [HttpGet("staffing-employees")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<StaffingEmployeeOption>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> StaffingEmployees(DateOnly day, Guid? purchaseRequestId, CancellationToken cancellationToken) =>
        (await staffing.EmployeesAsync(day, cancellationToken, purchaseRequestId)).ToActionResult(Ok);

    [HttpGet("{id:guid}/staffing")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<PurchaseShiftInvitationView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Staffing(Guid id, CancellationToken cancellationToken) =>
        (await staffing.InvitationsAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>Sends the staffing plan and asks the chosen staff for the shift; the request is then Awaiting staff.</summary>
    [HttpPost("{id:guid}/staffing")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<PurchaseStaffingView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PlanStaffing(Guid id, PlanPurchaseStaffing request, CancellationToken cancellationToken) =>
        (await staffing.PlanAsync(id, request, cancellationToken)).ToActionResult(Ok);
}
