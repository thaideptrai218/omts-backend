namespace OMTS.Application.Features.Harvest;

/// <summary>A cage the trader reported weighed wrong or left out, in the latest report, with the cooperative's answer once it sent the weighing again (owner decision of 02/12/2026).</summary>
/// <param name="CooperativeKg">The cooperative's kg of the cage when the trader reported it; 0 when it had not weighed it.</param>
/// <param name="TraderKg">The kg the trader says the cage has.</param>
/// <param name="Answer">Null while the report waits for the cooperative.</param>
public sealed record LotCageDisputeView(
    Guid Id, int Round, int CageNumber, decimal? CooperativeKg, decimal TraderKg, string? TraderNote, DateTimeOffset ReportedAt, LotCageDisputeAnswerView? Answer);
