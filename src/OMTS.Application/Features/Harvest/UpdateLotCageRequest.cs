namespace OMTS.Application.Features.Harvest;

/// <summary>A cage weighed again, put under another product of the lot, or moved to another sheet of the lot.</summary>
/// <param name="ProductId">One of the products of the lot's lines. Left out, the product of the lot's only line, or none for a lot with no lines (when the cage only moves, its own product stays).</param>
/// <param name="Kg">Above 0, at most 3 decimals. Left out while the cage moves, its kg stay.</param>
/// <param name="MoveToSheetId">Another sheet of the same lot to move the cage to: it takes the next number there. Neither sheet may have an invoice; once either is completed only the Owner moves a cage.</param>
public sealed record UpdateLotCageRequest(Guid? ProductId, decimal? Kg, Guid? MoveToSheetId = null);
