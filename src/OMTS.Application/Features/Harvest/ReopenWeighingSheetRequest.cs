namespace OMTS.Application.Features.Harvest;

/// <summary>"Mở lại phiếu cân", with the reason.</summary>
public sealed record ReopenWeighingSheetRequest(string? RowVersion, string? Reason = null);
