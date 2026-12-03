using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OMTS.Api.Common;
using OMTS.Api.Filters;
using OMTS.Application.Features.AccessManagement.Dtos;
using OMTS.Application.Features.Harvest;

namespace OMTS.Api.Controllers.Sales;

/// <summary>
/// The weighing sheets of the logged-in trader (owner decisions of 24/11/2026 and 03/12/2026): the sheets made for the trader's orders, the trader's own cages weighed beside the cooperative, and the agreement
/// to the cooperative's completed weighing that the sheet needs before it is invoiced. The <c>{id}</c> of a route is a sheet's, or a lot's with a single sheet that is the trader's (the routes of before the
/// sheets). Only the trader's own sheets: another answers 404.
/// </summary>
[ApiController]
[Authorize]
[RequireTrader]
[Route("api/me/weighings")]
public sealed class MyWeighingsController(TraderWeighingService weighings) : ControllerBase
{
    /// <summary>The trader's sheets, the latest harvest first, <c>pageSize</c> up to 100.</summary>
    [HttpGet]
    [ProducesResponseType<Paged<TraderWeighingRow>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(int page = 1, int pageSize = 20, CancellationToken cancellationToken = default) =>
        Ok(await weighings.PageAsync(page, pageSize, cancellationToken));

    /// <summary>The sheet: the cooperative's cages beside the trader's, and the agreement.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<WeighingSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        (await weighings.SheetAsync(id, cancellationToken)).ToActionResult(Ok);

    /// <summary>One more cage as the trader weighed it; the same <c>clientOperationId</c> sent again weighs nothing. 400 MSG-GEN-01 on <c>Kg</c>; 409 MSG-GEN-09 once the lot is Closed or the sheet is invoiced.</summary>
    [HttpPost("{id:guid}/cages")]
    [ProducesResponseType<WeighingSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AddCage(Guid id, AddTraderCageRequest request, CancellationToken cancellationToken) =>
        (await weighings.AddCageAsync(id, request, cancellationToken)).ToActionResult(Ok);

    [HttpPut("{id:guid}/cages/{cageId:guid}")]
    [ProducesResponseType<WeighingSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateCage(Guid id, Guid cageId, UpdateTraderCageRequest request, CancellationToken cancellationToken) =>
        (await weighings.UpdateCageAsync(id, cageId, request, cancellationToken)).ToActionResult(Ok);

    [HttpDelete("{id:guid}/cages/{cageId:guid}")]
    [ProducesResponseType<WeighingSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveCage(Guid id, Guid cageId, CancellationToken cancellationToken) =>
        (await weighings.RemoveCageAsync(id, cageId, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Agrees to the cooperative's completed weighing, at its kg. 409 MSG-GEN-09 while it is not completed or a cage waits for completing again; MSG06 when it was completed again since
    /// <c>rowVersion</c> was read.
    /// </summary>
    [HttpPost("{id:guid}/agree")]
    [ProducesResponseType<WeighingSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Agree(Guid id, AgreeLotWeighingRequest request, CancellationToken cancellationToken) =>
        (await weighings.AgreeAsync(id, request, cancellationToken)).ToActionResult(Ok);

    /// <summary>
    /// Reports cages of the cooperative's completed weighing as weighed wrong, each with the trader's kg and a note (owner decision of 02/12/2026); the cooperative weighs them again or keeps its kg
    /// with a reason, then sends the weighing again. 409 MSG-GEN-09 when it is not waiting for the trader; MSG06 when it was sent again since <c>rowVersion</c> was read; 400 MSG-GEN-01 on
    /// <c>Cages</c>, <c>Cage {n}</c>, <c>Cage {n} kg</c>, <c>Cage {n} note</c>.
    /// </summary>
    [HttpPost("{id:guid}/dispute")]
    [ProducesResponseType<WeighingSheetView>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Dispute(Guid id, DisputeLotWeighingRequest request, CancellationToken cancellationToken) =>
        (await weighings.DisputeAsync(id, request, cancellationToken)).ToActionResult(Ok);
}
