using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The cages of a weighing sheet are the cages counted at the harvest (owner decision of 30/11/2026): a lot of 20 cages is weighed as Lồng 1 … Lồng 20 on both sides, no more. A half-full cage is
/// still one cage, only lighter, so an older lot counted with a half (19.5) gets the next whole number of slots (20). The cooperative's cage 7 and the trader's cage 7 are the same cage on the scale.
/// </summary>
public static class LotCageSlots
{
    /// <summary>MSG-GEN-01 field of a cage number outside the lot's slots or already weighed.</summary>
    public const string NumberField = "Number";

    /// <summary>The slots of the lot: its harvested cages rounded up, at most <see cref="HarvestLotCage.MaxCages"/>.</summary>
    public static int Of(HarvestLot lot) => (int)Math.Min(HarvestLotCage.MaxCages, Math.Ceiling(lot.CageCount));

    /// <summary>
    /// The number a new cage takes: the one asked for when it is a free slot, otherwise the lowest free slot (a removed cage frees its slot). MSG-GEN-01 on <see cref="NumberField"/> for a number
    /// outside 1 … slots or already weighed, on <see cref="HarvestLotWeighingService.CagesField"/> once every slot is weighed.
    /// </summary>
    public static Result<int> Next(IEnumerable<int> taken, int slots, int? asked)
    {
        var used = taken.ToHashSet();
        if (asked is { } number)
        {
            return number >= 1 && number <= slots && !used.Contains(number)
                ? number
                : AppError.Invalid(NumberField, $"Choose a cage from 1 to {slots} that is not weighed yet; correct a weighed cage instead of weighing it again.");
        }

        for (var slot = 1; slot <= slots; slot++)
        {
            if (!used.Contains(slot))
            {
                return slot;
            }
        }

        return AppError.Invalid(HarvestLotWeighingService.CagesField, $"All {slots} cages of the lot are weighed; correct or remove a cage instead.");
    }
}
