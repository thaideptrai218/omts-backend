namespace OMTS.Application.Features.Harvest;

/// <summary>A weighing sheet closed by the Owner: when, and why when it was closed on the trader's behalf (null when the trader agreed).</summary>
public sealed record WeighingSheetClosure(DateTimeOffset ClosedAt, string? OnBehalfReason);
