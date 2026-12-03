namespace OMTS.Application.Features.Harvest;

/// <summary>"Chốt phiếu cân". <paramref name="OnBehalf"/>: for a trader who cannot weigh or agree, with a <paramref name="Reason"/>.</summary>
public sealed record CloseWeighingSheetRequest(string? RowVersion, bool OnBehalf = false, string? Reason = null);
