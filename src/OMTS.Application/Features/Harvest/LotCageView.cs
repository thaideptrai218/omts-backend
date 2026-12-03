namespace OMTS.Application.Features.Harvest;

/// <summary>One weighed cage of a lot, by number.</summary>
/// <param name="Number">The cage on the scale, 1 … the lot's cage slots.</param>
/// <param name="ProductId">The product of the cage; null for a lot with no product lines.</param>
/// <param name="WeighedAt">When the cage was weighed, or last corrected.</param>
public sealed record LotCageView(Guid Id, int Number, Guid? ProductId, decimal? Kg, DateTimeOffset WeighedAt);
