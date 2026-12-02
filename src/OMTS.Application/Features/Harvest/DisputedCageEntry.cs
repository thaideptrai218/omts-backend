namespace OMTS.Application.Features.Harvest;

/// <summary>A cage reported weighed wrong.</summary>
/// <param name="Number">A cage the cooperative weighed.</param>
/// <param name="Kg">The kg the trader says it has: above 0, at most 3 decimals.</param>
/// <param name="Note">At most 500 characters; optional.</param>
public sealed record DisputedCageEntry(int? Number, decimal? Kg, string? Note);
