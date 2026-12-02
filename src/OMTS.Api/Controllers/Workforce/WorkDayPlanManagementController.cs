using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.WorkDayPlans;

namespace OMTS.Api.Controllers.Workforce;

/// <summary>
/// The work-day plans (Kế hoạch ngày làm, KNL000001): the people who do one kind of work (Thu hoạch, Ươm giống, Thả giống, or another job type as Việc khác) in one place on one day. The filters need the right in some zone; the services check the zone of
/// each plan. The Owner acts in every zone; a Zone Manager in its own zones. A harvest plan is made with its line of a harvest plan (<c>POST /api/harvest-plans</c>), never here. Every staffing route answers the whole plan
/// (<c>members</c> and <c>outsiders</c> included) so the screen replaces its copy.
/// </summary>
[ApiController]
[Authorize]
[Route("api/work-day-plans")]
public sealed class WorkDayPlanManagementController(
    WorkDayPlanCrudService plans, WorkDayPlanStaffingService staffing, WorkDayPlanOutsiderService outsiders, WorkDayPlanAttendanceService attendance,
    EmployeeRequestService employeeRequests) : ControllerBase
{
    /// <summary>
    /// Điểm danh: a QR code for the open session of the plan for the check-in (<c>action=CheckIn</c>) or the check-out (<c>action=CheckOut</c>), for its people to scan in the Mini App. The person in charge of the
    /// plan or the Owner, on the day of a plan locked ("Đã chốt") or In progress (409 PLAN_NOT_LOCKED before); 409 NO_OPEN_SESSION until a session is opened, SESSION_CLOSED once it ended. The code works 30 seconds,
    /// so the app asks for the next one before <c>expiresAt</c>.
    /// </summary>
    [HttpGet("{id:guid}/attendance-code")]
    [ProducesResponseType<PlanAttendanceCodeView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AttendanceCode(Guid id, string? action, CancellationToken cancellationToken) =>
        (await attendance.IssueCodeAsync(id, action, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Opens the attendance session of the plan for <c>action</c> (<c>CheckIn</c> or <c>CheckOut</c>), with the position of the person who opens it: <c>zaloAccessToken</c> and <c>locationToken</c> from the Mini App
    /// (exchanged on the server) or <c>browserLocation</c> { lat, lng, accuracy } from the web. Answers the session and its first code. 409 LOCATION_REQUIRED without a position, SESSION_ALREADY_OPEN when one is open.
    /// </summary>
    [HttpPost("{id:guid}/attendance-sessions")]
    [ProducesResponseType<AttendanceSessionOpened>(StatusCodes.Status201Created)]
    public async Task<IActionResult> OpenAttendanceSession(Guid id, OpenAttendanceSessionRequest request, CancellationToken cancellationToken) =>
        (await attendance.OpenSessionAsync(id, request, cancellationToken)).ToActionResult(r => StatusCode(StatusCodes.Status201Created, r));

    /// <summary>The open session of the plan for <c>action</c> with who scanned and the refused scans, to poll while the code is on the screen; 404 when none is open.</summary>
    [HttpGet("{id:guid}/attendance-sessions/current")]
    [ProducesResponseType<AttendanceSessionLive>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CurrentAttendanceSession(Guid id, string? action, CancellationToken cancellationToken) =>
        (await attendance.GetSessionAsync(id, action, cancellationToken)).ToActionResult(Ok);

    /// <summary>Lengthens the session by the session minutes of the settings (default 15).</summary>
    [HttpPost("{id:guid}/attendance-sessions/{sessionId:guid}/extend")]
    [ProducesResponseType<AttendanceSessionView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ExtendAttendanceSession(Guid id, Guid sessionId, CancellationToken cancellationToken) =>
        (await attendance.ExtendSessionAsync(id, sessionId, cancellationToken)).ToActionResult(Ok);

    /// <summary>Closes the session at once; its codes stop working.</summary>
    [HttpPost("{id:guid}/attendance-sessions/{sessionId:guid}/close")]
    [ProducesResponseType<AttendanceSessionView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CloseAttendanceSession(Guid id, Guid sessionId, CancellationToken cancellationToken) =>
        (await attendance.CloseSessionAsync(id, sessionId, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Điểm danh from the Mini App: the caller, whose account is linked to an employee profile, scanned the QR code the person in charge of a plan showed; the check-in or check-out it stands for is
    /// recorded for the caller. Body: <c>code</c>, <c>zaloAccessToken</c>, <c>locationToken</c>, <c>deviceId</c>. The employee app sends the same to <c>POST api/me/attendance-scans</c>.
    /// </summary>
    [HttpPost("attendance-scans")]
    [ProducesResponseType<PlanAttendanceScanned>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ScanAttendance(ScanPlanAttendance request, CancellationToken cancellationToken) =>
        (await attendance.ScanAsync(request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The request for a missed check-in or check-out the Mini App sends from a refused scan when it signed in with an account linked to an employee profile (no employee app token): the same body and answer as
    /// <c>POST api/me/leave-requests</c> (<c>type</c>, <c>day</c>, <c>requestedTime</c>, <c>reason</c>, <c>clientOperationId</c>, <c>scanAttemptId</c> of the refusal). 403 for an account with no profile.
    /// </summary>
    [HttpPost("attendance-requests")]
    [ProducesResponseType<EmployeeRequestView>(StatusCodes.Status201Created)]
    public async Task<IActionResult> SubmitAttendanceRequest(SubmitEmployeeRequest request, CancellationToken cancellationToken) =>
        (await employeeRequests.SubmitAsync(request, cancellationToken)).ToActionResult(r => StatusCode(StatusCodes.Status201Created, r));

    /// <summary>The person in charge records the check-in of a confirmed person of the plan by hand (for one who cannot scan); optional body <c>reason</c>, required after a refused scan of the person; answers the plan.</summary>
    [HttpPost("{id:guid}/members/{memberId:guid}/check-in")]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MemberCheckIn(Guid id, Guid memberId, [FromBody] RecordMemberAttendanceRequest? request, CancellationToken cancellationToken) =>
        (await attendance.RecordForMemberAsync(id, memberId, isCheckIn: true, request?.Reason, cancellationToken)).ToActionResult(Ok);

    /// <summary>The person in charge records the check-out of a confirmed person of the plan by hand; optional body <c>reason</c>, required after a refused scan of the person; answers the plan.</summary>
    [HttpPost("{id:guid}/members/{memberId:guid}/check-out")]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MemberCheckOut(Guid id, Guid memberId, [FromBody] RecordMemberAttendanceRequest? request, CancellationToken cancellationToken) =>
        (await attendance.RecordForMemberAsync(id, memberId, isCheckIn: false, request?.Reason, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The plans of the days <c>from</c> to <c>to</c> (at most 62 days) in the zones of <c>zoneIds</c> (the header zone filter; none = every zone the caller sees), by date then code, without members. The reads (this list, the
    /// plan and <c>day-options</c>) are open to the Owner, a Zone Manager (WORK_ASSIGNMENTS in some zone) and the Accountant (read only); the service answers 403 to anyone else.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<WorkDayPlanItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] WorkDayPlanListQuery query, CancellationToken cancellationToken) =>
        (await plans.ListAsync(query, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The outsider lines (people hired outside) with their plan, for the list of lines to pay: <c>paid</c> (false = still to pay; left out = both), <c>from</c> and <c>to</c> (plan days, any when left out) and <c>zoneIds</c>
    /// (none = every zone). Plans that are cancelled are left out. Needs the right to read payroll: the Owner and the Accountant. Paying is <c>POST {id}/outsiders/{outsiderId}/pay</c>.
    /// </summary>
    [HttpGet("outsider-hires")]
    [RequirePermission(PermissionFunctions.Payroll, PermissionAction.View, PermissionScope.NoZone)]
    [ProducesResponseType<IReadOnlyList<OutsiderHireListItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OutsiderHires([FromQuery] OutsiderHireListQuery query, CancellationToken cancellationToken) =>
        (await outsiders.ListAsync(query, cancellationToken)).ToActionResult(Ok);

    /// <summary>The plans of one day the caller can staff and that are not over: the plans to invite someone into. The Accountant reads the plans of the day that are not over, though it cannot staff them.</summary>
    [HttpGet("day-options")]
    [ProducesResponseType<IReadOnlyList<WorkDayPlanItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> DayOptions([FromQuery] WorkDayPlanDayQuery query, CancellationToken cancellationToken) =>
        (await plans.DayOptionsAsync(query, cancellationToken)).ToActionResult(Ok);

    /// <summary>The people who can be in charge of a plan in the zone: the caller, and for the Owner the Zone Managers of the zone.</summary>
    [HttpGet("responsibles")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<WorkDayPlanResponsible>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Responsibles([FromQuery] Guid zoneId, CancellationToken cancellationToken) =>
        (await plans.ResponsiblesAsync(zoneId, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The rafts of the zone a Seeding plan can be made for: <c>canSeed</c> with <c>reasonCode</c> NO_SEED_LOT or NO_FREE_LANE and the sentence when not, and <c>hasSeedLots</c> for the zone. The same rules refuse the create
    /// and update of a Seeding plan with 409. <c>batches</c> are the ready nursery batches of the zone with seed left (<c>piecesLeft</c>, <c>reservedByPlans</c>, <c>available</c>); pass <c>planId</c> when editing a plan so
    /// that plan's own reservation is not counted.
    /// </summary>
    [HttpGet("seeding-options")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanSeedingOptions>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SeedingOptions([FromQuery] WorkDayPlanSeedingOptionsQuery query, CancellationToken cancellationToken) =>
        (await plans.SeedingOptionsAsync(query, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// The seed lots in stock a nursery Start plan in the zone can take from: <c>onHand</c>, <c>reservedByPlans</c> (what the other open Start plans expect) and <c>available</c>. Pass <c>planId</c> when editing a plan so that
    /// plan's own reservation is not counted.
    /// </summary>
    [HttpGet("seed-lot-options")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<WorkDayPlanSeedLotOption>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SeedLotOptions([FromQuery] WorkDayPlanSeedLotOptionsQuery query, CancellationToken cancellationToken) =>
        (await plans.SeedLotOptionsAsync(query, cancellationToken)).ToActionResult(Ok);

    /// <summary>The job types a plan of kind Other can use: In Use, by name, without Thu hoạch, Ươm and Treo giống (those have their own kinds).</summary>
    [HttpGet("other-job-options")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<WorkDayPlanJobTypeRef>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> OtherJobOptions(CancellationToken cancellationToken) =>
        (await plans.OtherJobOptionsAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>The job type that pays each kind of field plan (Thu hoạch, Ươm, Thả giống) and, for a caller who may read pay rates, its pay of one công today.</summary>
    [HttpGet("field-job-options")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<WorkDayFieldJobOption>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> FieldJobOptions(CancellationToken cancellationToken) =>
        (await plans.FieldJobOptionsAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>Warnings for the picker of employees on a day (approved leave, work elsewhere, already checked in); never a block.</summary>
    [HttpGet("availability")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<IReadOnlyList<WorkDayAvailabilityRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Availability([FromQuery] DateOnly date, [FromQuery] Guid[]? employeeIds, CancellationToken cancellationToken) =>
        (await staffing.AvailabilityAsync(date, employeeIds, cancellationToken)).ToActionResult(Ok);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) => (await plans.GetAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>A nursery, seeding or other-job plan. A harvest plan is refused (409): it comes from a line of a harvest plan.</summary>
    [HttpPost]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Create(SaveWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.CreateAsync(request, cancellationToken)).ToActionResult(Ok);

    [HttpPut("{id:guid}")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(Guid id, SaveWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.UpdateAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/cancel")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Delete, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(Guid id, CancelWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.CancelAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>"Hoàn thành" for a nursery or seeding plan that is Ready or running and whose day has come.</summary>
    [HttpPost("{id:guid}/complete")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Complete(Guid id, CompleteWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        (await plans.CompleteAsync(id, request, cancellationToken)).ToActionResult(Ok);

    // ---- People ----

    /// <summary>
    /// "Chốt lịch": the person in charge or the Owner fixes the team of a plan that has not started. Body <c>{"confirmShort": true}</c> locks a plan short of people; without it 409 <c>CONFIRM_SHORT</c> asks the question.
    /// Pending invitations end as Unsuccessful, the team is told "Lịch đã chốt"; no more invitations or confirmations until it is opened again.
    /// </summary>
    [HttpPost("{id:guid}/lock")]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Lock(Guid id, LockWorkDayPlanRequest? request, CancellationToken cancellationToken) =>
        (await staffing.LockAsync(id, request ?? new LockWorkDayPlanRequest(), cancellationToken)).ToActionResult(Ok);

    /// <summary>"Mở lại lịch": a locked plan that has not started goes back to Ready or Staffing, so people can be added again; the team is told.</summary>
    [HttpPost("{id:guid}/unlock")]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Unlock(Guid id, UnlockWorkDayPlanRequest? request, CancellationToken cancellationToken) =>
        (await staffing.UnlockAsync(id, request ?? new UnlockWorkDayPlanRequest(), cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/invite")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Invite(Guid id, InviteWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        (await staffing.InviteAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/members/{memberId:guid}/confirm")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Confirm(Guid id, Guid memberId, ConfirmWorkDayMemberRequest request, CancellationToken cancellationToken) =>
        (await staffing.ConfirmAsync(id, memberId, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Confirms for an employee who may not be on the plan yet, with no invitation and no invitation notice (the person in charge has their word by phone). Same rules as <c>members/{memberId}/confirm</c>.</summary>
    [HttpPost("{id:guid}/members/confirm-employee")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ConfirmEmployee(Guid id, ConfirmWorkDayEmployeeRequest request, CancellationToken cancellationToken) =>
        (await staffing.ConfirmEmployeeAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPost("{id:guid}/members/{memberId:guid}/remove")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveMember(Guid id, Guid memberId, RemoveWorkDayMemberRequest? request, CancellationToken cancellationToken) =>
        (await staffing.RemoveMemberAsync(id, memberId, request, cancellationToken)).ToActionResult(Ok);

    [HttpPut("{id:guid}/required-people")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Edit, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetRequiredPeople(Guid id, SetWorkDayRequiredPeopleRequest request, CancellationToken cancellationToken) =>
        (await staffing.SetRequiredPeopleAsync(id, request, cancellationToken)).ToActionResult(Ok);

    // ---- People hired outside ----

    [HttpPost("{id:guid}/outsiders")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AddOutsider(Guid id, SaveOutsiderHireRequest request, CancellationToken cancellationToken) =>
        (await outsiders.AddAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPut("{id:guid}/outsiders/{outsiderId:guid}")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateOutsider(Guid id, Guid outsiderId, SaveOutsiderHireRequest request, CancellationToken cancellationToken) =>
        (await outsiders.UpdateAsync(id, outsiderId, request, cancellationToken)).ToActionResult(Ok);

    [HttpDelete("{id:guid}/outsiders/{outsiderId:guid}")]
    [RequirePermission(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.AnyZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveOutsider(Guid id, Guid outsiderId, CancellationToken cancellationToken) =>
        (await outsiders.RemoveAsync(id, outsiderId, cancellationToken)).ToActionResult(Ok);

    /// <summary>Pays the line (cash voucher of the "Chi nhân công thuê ngoài" type). The right of paying wages: the Owner and the Accountant.</summary>
    [HttpPost("{id:guid}/outsiders/{outsiderId:guid}/pay")]
    [RequirePermission(PermissionFunctions.Payroll, PermissionAction.Create, PermissionScope.NoZone)]
    [ProducesResponseType<WorkDayPlanItem>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PayOutsider(Guid id, Guid outsiderId, PayOutsiderHireRequest request, CancellationToken cancellationToken) =>
        (await outsiders.PayAsync(id, outsiderId, request, cancellationToken)).ToActionResult(Ok);
}
