using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Sales.QualityClaims;

namespace OMTS.Api.Controllers;

/// <summary>
/// CLAIM-02 (SCR-CLAIM-02): the Cooperative Owner responds, and answers the price cuts the trader asks for (BF-05.1); Zone Managers only view, the claims of invoices in their zones (§I.4.4 R, PM
/// question). The Accountant has no right here.
/// </summary>
[ApiController]
[Route("api/quality-claims")]
[Authorize]
public sealed class QualityClaimsController(QualityClaimReadService reads, QualityClaimResponseService responses) : ControllerBase
{
    /// <summary>
    /// Those waiting for the Owner first (Awaiting response, Price cut requested), then newest first; <c>statusId</c> filters by status (3701 Awaiting response, 3702 Rejected, 3703 Accepted, 3704 Offer made,
    /// 3705 Offer declined, 3706 Resolved, 3707 Price cut requested). The page also
    /// carries <c>counts</c>: how many claims of the caller's zones stand in each status, whatever the filter (<c>awaitingResponse</c> is the badge).
    /// </summary>
    [HttpGet]
    [RequirePermission(PermissionFunctions.QualityClaims, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<QualityClaimsPage>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(int? statusId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default) =>
        Ok(await reads.SearchAsync(statusId, page, pageSize, cancellationToken));

    /// <summary>The counts alone, for the badge of the menu: the claims of the caller's zones in each status.</summary>
    [HttpGet("counts")]
    [RequirePermission(PermissionFunctions.QualityClaims, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<QualityClaimCounts>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Counts(CancellationToken cancellationToken) => Ok(await reads.CountsAsync(cancellationToken));

    /// <summary>The claim with its photos, the customer with the phone number, and the invoice with its lines, lots, kg, amounts, status and price cuts.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionFunctions.QualityClaims, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<QualityClaimView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        (await reads.GetAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Accepts the claim with an optional <c>note</c> and <c>rowVersion</c>; the claim is then Offer made and the trader chooses a return or asks for a price cut (BF-05.1). An <c>offer</c> is optional:
    /// <c>ReturnAllGoods</c>, or <c>PriceCutWholeInvoice</c> with its <c>priceCutAmount</c> (above 0, at most the invoice total, whole VND), is a suggestion the trader may accept as it stands. Changes nothing
    /// on the invoice or the debt; push and SMS to the trader.
    /// </summary>
    [HttpPost("{id:guid}/accept")]
    [RequireCooperativeOwner]
    [ProducesResponseType<QualityClaimView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Accept(Guid id, AcceptQualityClaim request, CancellationToken cancellationToken) =>
        (await responses.AcceptAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>Rejects with a required <c>note</c> and <c>rowVersion</c>; also when the invoice was cancelled or has a sales return.</summary>
    [HttpPost("{id:guid}/reject")]
    [RequireCooperativeOwner]
    [ProducesResponseType<QualityClaimView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reject(Guid id, RejectQualityClaim request, CancellationToken cancellationToken) =>
        (await responses.RejectAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// BF-05.1: agrees to the price cut the trader asked for (Price cut requested → Accepted), with an optional <c>note</c> and <c>rowVersion</c>; the price adjustment (SALE-07) then records it. 409 MSG-GEN-09
    /// when the claim does not wait for the Owner's answer to a price cut, MSG-CLAIM-03 when the invoice was cancelled or returned; push to the trader (MSG-CLAIM-08).
    /// </summary>
    [HttpPost("{id:guid}/approve-price-cut")]
    [RequireCooperativeOwner]
    [ProducesResponseType<QualityClaimView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ApprovePriceCut(Guid id, ApproveQualityClaimPriceCut request, CancellationToken cancellationToken) =>
        (await responses.ApprovePriceCutAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// BF-05.1: does not agree to the price cut the trader asked for and answers with the fields of an acceptance: another <c>offer</c> (a price cut with its <c>priceCutAmount</c>, or a return) or none,
    /// an optional <c>note</c> and <c>rowVersion</c>. The claim is Offer made again and the trader chooses; push to the trader (MSG-CLAIM-08).
    /// </summary>
    [HttpPost("{id:guid}/counter-offer")]
    [RequireCooperativeOwner]
    [ProducesResponseType<QualityClaimView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CounterOffer(Guid id, AcceptQualityClaim request, CancellationToken cancellationToken) =>
        (await responses.CounterAsync(id, request, cancellationToken)).ToActionResult(Ok);
}
