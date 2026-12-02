using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor.AttendanceSheet;
using OMTS.Domain.Enums;

namespace OMTS.Api.Controllers;

/// <summary>
/// The attendance sheet (Bảng chấm công): the employees of the caller's zones by day with a card per work-day plan, written by the Owner or a Zone Manager of the zone (ATTENDANCE Edit), and the review of
/// the requests of employees. Leave marks are tracking only. The service checks the zone of every card.
/// </summary>
[ApiController]
[Route("api/attendance")]
[Authorize]
public sealed class AttendanceSheetController(
    AttendanceSheetQueryService queries,
    AttendanceSheetCommandService commands,
    AttendanceRequestSheetService requests) : ControllerBase
{
    /// <summary>
    /// The sheet of <c>from</c> to <c>to</c> (at most 62 days): every Employed employee of the caller's zones, narrowed by a repeated <c>zoneIds</c>, <c>search</c> (name, code, phone) and <c>suspiciousOnly</c> (only the employees with a "Nghi vấn" card), with the cards of each day (how each time was recorded, the scan behind it and the refused scans), the
    /// công and paid minutes of each day and of the period (as payroll works them out), and the number of requests awaiting review.
    /// </summary>
    [HttpGet("sheet")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<AttendanceSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Sheet(DateOnly? from, DateOnly? to, [FromQuery] Guid[]? zoneIds, string? search, bool? suspiciousOnly, CancellationToken cancellationToken) =>
        (await queries.SheetAsync(from, to, zoneIds, search, suspiciousOnly == true, cancellationToken)).ToActionResult(Ok);

    /// <summary>The people of a work-day plan, to choose who worked in place of an absent member.</summary>
    [HttpGet("plans/{planId:guid}/people")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<SheetPerson>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PlanPeople(Guid planId, CancellationToken cancellationToken) =>
        (await queries.PlanPeopleAsync(planId, cancellationToken)).ToActionResult(Ok);

    /// <summary>The history of the attendance of an employee on a day: time, action, method, who and what.</summary>
    [HttpGet("history")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<SheetHistoryEntry>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History(Guid? employeeId, DateOnly? day, CancellationToken cancellationToken) =>
        (await queries.HistoryAsync(employeeId, day, cancellationToken)).ToActionResult(Ok);

    /// <summary>One card: <c>Present</c> with <c>checkIn</c>/<c>checkOut</c> (<c>HH:mm</c>; a reason when they differ from the plan's), or <c>ExcusedLeave</c> / <c>UnexcusedLeave</c> with an optional substitute from the plan.</summary>
    [HttpPut("cards")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<SheetCardSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Mark(MarkCardRequest request, CancellationToken cancellationToken) =>
        (await commands.MarkAsync(request, cancellationToken)).ToActionResult(Ok);

    /// <summary>The same check-in and check-out for one to 100 cards; all or none is saved.</summary>
    [HttpPost("cards/bulk")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<SheetCardSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkMany(BulkMarkRequest request, CancellationToken cancellationToken) =>
        (await commands.MarkManyAsync(request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Hủy chấm công: removes the attendance of the day or the absence mark of the card.</summary>
    [HttpPost("cards/clear")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<SheetCardSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Clear(ClearCardRequest request, CancellationToken cancellationToken) =>
        (await commands.ClearAsync(request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Chuyển sang KNL khác: from <c>at</c> the employee works on another plan of the same day.</summary>
    [HttpPost("cards/move")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<SheetCardSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Move(MoveCardRequest request, CancellationToken cancellationToken) =>
        (await commands.MoveAsync(request, cancellationToken)).ToActionResult(Ok);

    /// <summary>The requests of employees: <c>statusId</c> (3801 Awaiting review, 3802 Approved, 3803 Rejected; none: those three), repeated <c>types</c>, <c>search</c> and the days they were sent (<c>sentFrom</c>, <c>sentTo</c>).</summary>
    [HttpGet("requests")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<SheetRequestRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Requests(
        int? statusId, [FromQuery] EmployeeRequestType[]? types, string? search, DateOnly? sentFrom, DateOnly? sentTo, CancellationToken cancellationToken) =>
        (await requests.ListAsync(statusId, types, search, sentFrom, sentTo, cancellationToken)).ToActionResult(Ok);

    /// <summary>Approves or rejects (the note is then required) one to 100 requests, each on its own; answers one outcome per request.</summary>
    [HttpPost("requests/review")]
    [RequirePermission(PermissionFunctions.Attendance, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<ReviewOutcome>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Review(ReviewRequestsRequest request, CancellationToken cancellationToken) =>
        (await requests.ReviewAsync(request, cancellationToken)).ToActionResult(Ok);
}
