using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.AccessManagement.Dtos;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor;

namespace OMTS.Api.Controllers;

/// <summary>
/// LABOR-11 – job types and hourly rates: the Accountant and the Cooperative Owner (§I.4.4); a job type has no zone, so any
/// pair of the Accountant opens them (BR-FARM-08). A Zone Manager only reads the names to choose from, for a profile.
/// </summary>
[ApiController]
[Route("api/job-types")]
[Authorize]
public sealed class JobTypesController(JobTypeService jobTypes, PayRateService rates, ShiftRateService shiftRates, JobTypeQueryService queries) : ControllerBase
{
    /// <summary>
    /// <c>sortBy</c> is name (default), rate, effectiveFrom or status with <c>sortDir</c> asc (default) or desc, over the whole result
    /// before paging, then by id. The rate and its date are those in force today. A value that does not exist is 400 MSG-GEN-01.
    /// </summary>
    [HttpGet]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<Paged<JobTypeView>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        string? search, int? statusId, string? sortBy, string? sortDir, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default) =>
        (await queries.SearchAsync(search, statusId, sortBy, sortDir, page, pageSize, cancellationToken)).ToActionResult(Ok);

    /// <summary>LABOR-01: the job types In Use, by name, without rates.</summary>
    [HttpGet("options")]
    [RequirePermission(PermissionFunctions.LaborWorkers, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<JobTypeOption>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Options(CancellationToken cancellationToken) => Ok(await queries.OptionsAsync(cancellationToken));

    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        (await queries.GetAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>LABOR-11.1: the job type with its first rate.</summary>
    [HttpPost]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Add(AddJobTypeRequest request, CancellationToken cancellationToken) =>
        (await jobTypes.AddAsync(request, cancellationToken)).ToActionResult(j => StatusCode(StatusCodes.Status201Created, j));

    /// <summary>LABOR-11.0: a new rate from its date; the date of an existing rate replaces it. Ask MSG-LABOR-27 first.</summary>
    [HttpPost("{id:guid}/rates")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeRate(Guid id, ChangeRateRequest request, CancellationToken cancellationToken) =>
        (await rates.ChangeRateAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>A new shift rate (the pay of one shift of this job type) from its date; the date of an existing shift rate replaces it. Same rules as the hourly rate, including MSG-LABOR-04.</summary>
    [HttpPost("{id:guid}/shift-rates")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeShiftRate(Guid id, ChangeShiftRateRequest request, CancellationToken cancellationToken) =>
        (await shiftRates.ChangeShiftRateAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>LABOR-11.3. Ask MSG-GEN-04 first.</summary>
    [HttpPut("{id:guid}/name")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Rename(Guid id, RenameJobTypeRequest request, CancellationToken cancellationToken) =>
        (await jobTypes.RenameAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>The kind of work-day plan (Harvest, Nursery, Seeding) whose people are paid as this job type; empty for none. 409 MSG-GEN-02 naming <c>PlanKind</c> when another job type In Use has the kind.</summary>
    [HttpPut("{id:guid}/plan-kind")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetPlanKind(Guid id, SetPlanKindRequest request, CancellationToken cancellationToken) =>
        (await jobTypes.SetPlanKindAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>LABOR-11.2. Ask MSG-GEN-04 first.</summary>
    [HttpPost("{id:guid}/discontinue")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Discontinue(Guid id, JobTypeStatusRequest request, CancellationToken cancellationToken) =>
        (await jobTypes.DiscontinueAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>LABOR-11.2. Ask MSG-GEN-04 first.</summary>
    [HttpPost("{id:guid}/resume")]
    [RequirePermission(PermissionFunctions.PayRules, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<JobTypeSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Resume(Guid id, JobTypeStatusRequest request, CancellationToken cancellationToken) =>
        (await jobTypes.ResumeAsync(id, request, cancellationToken)).ToActionResult(Ok);
}
