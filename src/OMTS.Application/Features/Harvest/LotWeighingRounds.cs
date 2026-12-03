using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The weighing sent back and forth between the cooperative and the trader of a sheet (owner decision of 02/12/2026): completing the weighing sends it; the trader agrees or reports wrong cages (a round, counted per sheet);
/// the cooperative answers every cage of the round when it sends the weighing again. The sheet must be read with its cages and its cage disputes.
/// </summary>
public static class LotWeighingRounds
{
    public const int MaxNoteLength = 500;

    /// <summary>The rows of the latest report of the sheet, by cage number; empty when the trader never reported a cage.</summary>
    public static IReadOnlyList<HarvestLotCageDispute> Latest(HarvestLotWeighingSheet sheet)
    {
        if (sheet.CageDisputes.Count == 0)
        {
            return [];
        }

        var round = sheet.CageDisputes.Max(d => d.Round);
        return [.. sheet.CageDisputes.Where(d => d.Round == round).OrderBy(d => d.CageNumber)];
    }

    /// <summary>The rows of the latest report the cooperative has not answered yet.</summary>
    public static IReadOnlyList<HarvestLotCageDispute> Open(HarvestLotWeighingSheet sheet) => [.. Latest(sheet).Where(d => d.AnsweredAt is null)];

    /// <summary>The stage of a sheet that has a trader: agreed first, then a report waiting for the cooperative, then a weighing not completed, else waiting for the trader.</summary>
    public static LotWeighingStage Stage(HarvestLot lot, HarvestLotWeighingSheet sheet) =>
        sheet.IsWeighingAgreed || sheet.IsWeighingClosed ? LotWeighingStage.Agreed
        : Open(sheet).Count > 0 ? LotWeighingStage.AwaitingCooperative
        : sheet.WeighedKg is null || LotWeighingSheetBuilder.NeedsCompleting(lot, sheet) ? LotWeighingStage.Weighing
        : LotWeighingStage.AwaitingTrader;

    /// <summary>
    /// The stage of a lot on the lot list: that of its sheets that have a trader, the one that asks most of the cooperative first (a report to answer, then a weighing to complete, then the trader's turn, then agreed);
    /// null when no sheet has a trader. The lot must be read with its product lines and its sheets, their cages, reports and order's customer.
    /// </summary>
    public static LotWeighingStage? LotStage(HarvestLot lot)
    {
        var stages = lot.Sheets.Where(s => SheetOrderFacts.TraderAccountOf(s) is not null).Select(s => Stage(lot, s)).ToList();
        if (stages.Count == 0)
        {
            return null;
        }

        foreach (var first in new[] { LotWeighingStage.AwaitingCooperative, LotWeighingStage.Weighing, LotWeighingStage.AwaitingTrader })
        {
            if (stages.Contains(first))
            {
                return first;
            }
        }

        return LotWeighingStage.Agreed;
    }

    /// <summary>The trader may report a cage that either side weighed on the sheet: one the cooperative weighed, or one only the trader weighed (owner decision of 02/12/2026).</summary>
    public static bool MayReport(HarvestLotWeighingSheet sheet, int number) =>
        number >= 1 && (sheet.Cages.Any(c => c.Number == number) || sheet.TraderCages.Any(c => c.Number == number));

    /// <summary>
    /// The answer the cooperative's sheet gives to a reported cage: its kg changed, or it stayed with a reason. A cage that is not on the sheet (still left out, or taken off) needs a reason too.
    /// Null while the cage has no answer.
    /// </summary>
    /// <param name="currentKg">The cooperative's kg of the cage now; null when it is not on the sheet.</param>
    public static (CageDisputeAnswer Answer, decimal Kg)? AnswerTo(HarvestLotCageDispute dispute, decimal? currentKg, string? note)
    {
        var kg = currentKg ?? 0m;
        var changed = kg != dispute.CooperativeKg;
        if ((note is null && (kg == 0m || !changed)) || note?.Length > MaxNoteLength)
        {
            return null;
        }

        return (changed ? CageDisputeAnswer.Reweighed : CageDisputeAnswer.Kept, kg);
    }

    /// <summary>Trimmed text, blank as null.</summary>
    public static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
