namespace OMTS.Application.Features.Harvest;

/// <summary>The weighing of a lot closed by the Owner: when, and why when it was closed on the trader's behalf (null when the trader agreed).</summary>
public sealed record LotWeighingClosure(DateTimeOffset ClosedAt, string? OnBehalfReason);
