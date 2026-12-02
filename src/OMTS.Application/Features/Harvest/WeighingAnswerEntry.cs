namespace OMTS.Application.Features.Harvest;

/// <summary>The cooperative's note to a cage the trader reported, sent with the weighing completed again: the reason when its kg is kept or the cage is not on the sheet (required then), optional when weighed again.</summary>
public sealed record WeighingAnswerEntry(int? CageNumber, string? Note);
