namespace OMTS.Application.Features.Harvest;

/// <summary>"Mở lại phiếu cân", with the reason the trader is told.</summary>
public sealed record ReopenLotWeighingRequest(string? RowVersion, string? Reason);
