namespace OMTS.Application.Features.Harvest;

/// <summary>One cage as the trader weighed it; compared with the cooperative's cage of the same number.</summary>
/// <param name="Number">The cage on the scale, 1 … the lot's cage slots.</param>
/// <param name="WeighedAt">When the cage was weighed, or last corrected.</param>
public sealed record LotTraderCageView(Guid Id, int Number, decimal Kg, DateTimeOffset WeighedAt);
