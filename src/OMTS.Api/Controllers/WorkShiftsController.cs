using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.WorkDayPlans;

namespace OMTS.Api.Controllers;

/// <summary>The setup of attendance: the named work shifts and the work-day plan gate. The Cooperative Owner changes shifts; whoever makes work-day plans reads them to choose from.</summary>
[ApiController]
[Route("api")]
[Authorize]
public sealed class WorkShiftsController(WorkShiftService shifts, WorkDayPlanGates gates) : ControllerBase
{
    /// <summary>Every shift, active or not, by start time, with its zones and whether a plan uses it.</summary>
    [HttpGet("work-shifts")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<WorkShiftView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) => Ok(await shifts.ListAsync(cancellationToken));

    [HttpPost("work-shifts")]
    [RequireCooperativeOwner]
    [ProducesResponseType<WorkShiftSaved>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Add(SaveWorkShiftRequest request, CancellationToken cancellationToken) =>
        (await shifts.AddAsync(request, cancellationToken)).ToActionResult(s => StatusCode(StatusCodes.Status201Created, s));

    [HttpPut("work-shifts/{id:guid}")]
    [RequireCooperativeOwner]
    [ProducesResponseType<WorkShiftSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Change(Guid id, SaveWorkShiftRequest request, CancellationToken cancellationToken) =>
        (await shifts.ChangeAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Only while no work-day plan names the shift: 409 MSG-GEN-09 with <c>reasonCode</c> SHIFT_IN_USE otherwise.</summary>
    [HttpDelete("work-shifts/{id:guid}")]
    [RequireCooperativeOwner]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
        (await shifts.DeleteAsync(id, cancellationToken)).ToActionResult(_ => NoContent());

    /// <summary>
    /// Whether a field job is checked in and recorded only from a work-day plan (the <c>WorkPlans:RequirePlan</c> setting of the server). Read only: it is changed in the server configuration, not here.
    /// </summary>
    [HttpGet("work-plan-settings")]
    [RequireCooperativeOwner]
    [ProducesResponseType<WorkPlanSettingsView>(StatusCodes.Status200OK)]
    public IActionResult GetPlanSettings() => Ok(new WorkPlanSettingsView(gates.Required));
}

/// <param name="RequirePlan">A field job is checked in and recorded only from a work-day plan that has its people.</param>
public sealed record WorkPlanSettingsView(bool RequirePlan);
