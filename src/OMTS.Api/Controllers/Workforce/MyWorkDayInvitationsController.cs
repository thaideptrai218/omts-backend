using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Application.Features.WorkDayPlans;

namespace OMTS.Api.Controllers.Workforce;

/// <summary>
/// The invitations to work-day plans of the employee profile linked to the caller's account, answered in the Mini App (owner decision of 30/11/2026). The employee is the one of the session: the client never
/// names an employee. Called with the account token, as <c>api/me/purchase-shifts</c>; the notice WORK_DAY_PLAN_INVITED opens it.
/// </summary>
[ApiController]
[Authorize]
[Route("api/me/work-day-invitations")]
public sealed class MyWorkDayInvitationsController(WorkDayPlanStaffingService staffing) : ControllerBase
{
    /// <summary>The caller's places on the plans of today or later, in any state, with <c>canAnswer</c> for an invitation still waiting. 403 for an account with no employee profile.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<MyWorkDayInvitation>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Mine(CancellationToken cancellationToken) =>
        (await staffing.MyInvitationsAsync(cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Accept (<c>accept</c> true) or decline (false, optional <c>reason</c>) the invitation of the plan <c>planId</c>. Answers the invitation as it now stands: Accepted, Declined, or Unsuccessful when the plan was
    /// already full, locked or over or the deadline had passed (200). The same answer again returns the stored state; a person who declined may accept until the deadline. 400 <c>Accept</c> when it is missing; 403 for an
    /// employee who left; 409 MSG-GEN-09 with <c>reasonCode</c> NOT_PENDING (a no after a yes, or a past day), BUSY_ELSEWHERE (another plan of the day at an overlapping time, or other work) or CANNOT_ACCEPT (the assignment
    /// was refused; the sentence tells the employee to ask the person in charge).
    /// </summary>
    [HttpPost("{planId:guid}/response")]
    [ProducesResponseType<MyWorkDayInvitation>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Answer(Guid planId, AnswerWorkDayInvitationRequest request, CancellationToken cancellationToken) =>
        (await staffing.AnswerAsync(planId, request, cancellationToken)).ToActionResult(Ok);
}
