namespace OMTS.Application.Features.Harvest;

/// <summary>One cage put on the scale.</summary>
/// <param name="ClientOperationId">
/// Made by the app for this cage, so sending it again after a lost answer does not weigh the cage twice: the cage already saved under it is kept as it is. Optional.
/// </param>
/// <param name="ProductId">The product of the cage, one of the products of the lot's lines. Left out, the product of the lot's only line (a lot holds one line), or none for a lot with no lines.</param>
/// <param name="Kg">Above 0, at most 3 decimals.</param>
/// <param name="Number">The cage on the scale of the sheet, 1 … 1000, not weighed on the sheet yet. Left out, the lowest number not taken on the sheet.</param>
public sealed record AddLotCageRequest(Guid? ClientOperationId, Guid? ProductId, decimal? Kg, int? Number = null);
