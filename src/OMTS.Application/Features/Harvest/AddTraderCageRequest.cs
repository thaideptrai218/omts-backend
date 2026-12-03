namespace OMTS.Application.Features.Harvest;

/// <summary>One cage the trader put on the scale, beside the cooperative.</summary>
/// <param name="ClientOperationId">Made by the app for this cage, so sending it again after a lost answer does not weigh the cage twice. Optional.</param>
/// <param name="Kg">Above 0, at most 3 decimals.</param>
/// <param name="Number">The cage on the scale of the sheet, 1 … 1000, not weighed by the trader yet. Left out, the lowest number the trader has not taken on the sheet.</param>
public sealed record AddTraderCageRequest(Guid? ClientOperationId, decimal? Kg, int? Number = null);
