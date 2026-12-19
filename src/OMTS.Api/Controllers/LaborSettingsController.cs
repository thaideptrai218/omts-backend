using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor;

namespace OMTS.Api.Controllers;

/// <summary>LABOR-15 – the attendance settings: only the Cooperative Owner changes them (§I.4.4); who makes work-day plans reads the hours table, to see the công of a plan while choosing its times.</summary>
[ApiController]
[Route("api")]
[Authorize]
public sealed class LaborSettingsController(AttendanceSettingsService attendance, AttendanceLocationSettingsService attendanceLocation) : ControllerBase
{
    [HttpGet("attendance-settings")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<AttendanceSettingsOverview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAttendance(CancellationToken cancellationToken) =>
        (await attendance.GetAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>The location rules of the attendance sessions: radius in metres, minutes a session lasts, whether a position is required.</summary>
    [HttpGet("attendance-location-settings")]
    [RequireCooperativeOwner]
    [ProducesResponseType<AttendanceLocationSettingsView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAttendanceLocation(CancellationToken cancellationToken) =>
        (await attendanceLocation.GetAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>Saves the location rules (MSG-GEN-05); they apply to the sessions opened after.</summary>
    [HttpPut("attendance-location-settings")]
    [RequireCooperativeOwner]
    [ProducesResponseType<AttendanceLocationSettingsSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SaveAttendanceLocation(UpdateAttendanceLocationSettingsRequest request, CancellationToken cancellationToken) =>
        (await attendanceLocation.UpdateAsync(request, cancellationToken)).ToActionResult(Ok);

    /// <summary>The settings from their date; the date of a saved version replaces it. Ask MSG-LABOR-35 first.</summary>
    [HttpPost("attendance-settings")]
    [RequireCooperativeOwner]
    [ProducesResponseType<AttendanceSettingsSaved>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SaveAttendance(SaveAttendanceSettingsRequest request, CancellationToken cancellationToken) =>
        (await attendance.SaveAsync(request, cancellationToken)).ToActionResult(Ok);
}
