using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Sales.PriceAdjustments;

namespace OMTS.Api.Controllers;

/// <summary>
/// The price cut that carries out an accepted offer of a quality claim: only the Cooperative Owner saves or cancels one; whoever views the claims of the zone of the invoice reads it. Saving it takes the amount the
/// trader accepted off the invoice total, so the customer debt falls by it; what the debt cannot take is paid back with a payment voucher of the cash book, and the claim becomes Resolved. Cancelling it reverses all three.
/// </summary>
[ApiController]
[Route("api/sales-price-adjustments")]
[Authorize]
public sealed class SalesPriceAdjustmentsController(SalesPriceAdjustmentService adjustments, SalesPriceAdjustmentViews views) : ControllerBase
{
    /// <summary>
    /// Before the save: for the claim (Accepted, offer <c>PriceCutWholeInvoice</c>) the invoice total, the <c>amount</c> asked about (default: the amount of the offer), how it splits into <c>debtPart</c> and
    /// <c>refundPart</c>, the debt after it and the claim <c>rowVersion</c>. Above 0 <c>refundPart</c> the save needs <c>refund.method</c>. 409 MSG-GEN-09 when the claim cannot be carried out.
    /// </summary>
    [HttpGet("preview")]
    [RequireCooperativeOwner]
    [ProducesResponseType<SalesPriceAdjustmentPreview>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview([FromQuery] Guid claimId, [FromQuery] decimal? amount, CancellationToken cancellationToken) =>
        (await adjustments.PreviewAsync(claimId, amount, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// <c>claimId</c> (Accepted, offer <c>PriceCutWholeInvoice</c>), <c>amount</c> (default: the amount the trader accepted; it must be that amount and at most the invoice total), <c>reason</c>, the claim
    /// <c>rowVersion</c>, and <c>refund</c> (<c>method</c> Cash or OtherTransfer, optional <c>bankReference</c> and <c>cashAccountId</c>) when the preview shows a <c>refundPart</c> above 0. 409 MSG-GEN-09 when the
    /// claim is not Accepted, the invoice is not Completed or it has a sales return (MSG-SALE-20); MSG06 when stale. 201 with the adjustment, the debt after it and the money owed back.
    /// </summary>
    [HttpPost]
    [RequireCooperativeOwner]
    [ProducesResponseType<SalesPriceAdjustmentSaved>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateSalesPriceAdjustmentRequest request, CancellationToken cancellationToken) =>
        (await adjustments.CreateAsync(request, cancellationToken)).ToActionResult(saved => StatusCode(StatusCodes.Status201Created, saved));

    /// <summary>The adjustment with its split, its voucher and its invoice total. 403 MSG-GEN-08 for the invoice of a zone whose claims the caller may not view.</summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionFunctions.QualityClaims, PermissionAction.View, PermissionScope.AnyZone)]
    [ProducesResponseType<SalesPriceAdjustmentView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        (await views.GetAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>Owner only: <c>reason</c> and the adjustment <c>rowVersion</c>. The cut comes off again, the voucher is cancelled and the claim is Accepted again. 409 MSG-GEN-09 when already cancelled; MSG06 when stale.</summary>
    [HttpPost("{id:guid}/cancel")]
    [RequireCooperativeOwner]
    [ProducesResponseType<SalesPriceAdjustmentView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(Guid id, CancelSalesPriceAdjustmentRequest request, CancellationToken cancellationToken) =>
        (await adjustments.CancelAsync(id, request, cancellationToken)).ToActionResult(Ok);
}
