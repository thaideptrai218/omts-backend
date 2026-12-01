namespace OMTS.Application.Features.Harvest;

/// <summary>The trader reports cages of the cooperative's completed weighing as weighed wrong (owner decision of 02/12/2026).</summary>
/// <param name="RowVersion">The version of the lot the weighing sheet was read at (NFR-09): a weighing sent again since answers MSG06.</param>
/// <param name="Cages">At least one cage, each once.</param>
public sealed record DisputeLotWeighingRequest(string? RowVersion, IReadOnlyList<DisputedCageEntry>? Cages);
