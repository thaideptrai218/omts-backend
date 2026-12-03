using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The weighing sent back and forth between the cooperative and the trader of a lot (owner decision of 02/12/2026): completing the weighing sends it; the trader agrees or reports wrong cages (a round);
/// the cooperative answers every cage of the round when it sends the weighing again. The lot must be read with its cages and its cage disputes.
/// </summary>
public static class LotWeighingRounds
{
    public const int MaxNoteLength = 500;

    /// <summary>The rows of the latest report, by cage number; empty when the trader never reported a cage.</summary>
    public static IReadOnlyList<HarvestLotCageDispute> Latest(HarvestLot lot)
    {
        if (lot.CageDisputes.Count == 0)
        {
            return [];
        }

        var round = lot.CageDisputes.Max(d => d.Round);
        return [.. lot.CageDisputes.Where(d => d.Round == round).OrderBy(d => d.CageNumber)];
    }

    /// <summary>The rows of the latest report the cooperative has not answered yet.</summary>
    public static IReadOnlyList<HarvestLotCageDispute> Open(HarvestLot lot) => [.. Latest(lot).Where(d => d.AnsweredAt is null)];

    /// <summary>The stage of a lot that has a trader: agreed first, then a report waiting for the cooperative, then a weighing not completed, else waiting for the trader.</summary>
    public static LotWeighingStage Stage(HarvestLot lot, IReadOnlyList<HarvestLotCage> cages) =>
        lot.IsWeighingAgreed || lot.IsWeighingClosed ? LotWeighingStage.Agreed
        : Open(lot).Count > 0 ? LotWeighingStage.AwaitingCooperative
        : lot.WeighedKg is null || LotWeighingSheetBuilder.NeedsCompleting(lot, cages) ? LotWeighingStage.Weighing
        : LotWeighingStage.AwaitingTrader;

    /// <summary>The trader may report a cage the cooperative weighed, a cage counted at the harvest it left out, or a cage over the count the trader weighed (owner decision of 02/12/2026).</summary>
    public static bool MayReport(HarvestLot lot, int number) =>
        number >= 1 && (number <= LotCageSlots.Of(lot) || lot.Cages.Any(c => c.Number == number) || lot.TraderCages.Any(c => c.Number == number));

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
