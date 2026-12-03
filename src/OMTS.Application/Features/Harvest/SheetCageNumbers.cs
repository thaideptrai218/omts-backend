using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The cages of a weighing sheet are numbered by the sheet (Lồng 1, 2 … in the order they went on the scale): there are no fixed slots, a sheet holds as many cages as are weighed on it. A new cage takes the lowest
/// number not taken on its sheet, a removed cage frees its number, and the cooperative's cage 7 and the trader's cage 7 of one sheet are the same cage on the scale. The lot only counts its cages over every sheet
/// (<see cref="LotCageCount"/>).
/// </summary>
public static class SheetCageNumbers
{
    /// <summary>MSG-GEN-01 field of a cage number below 1, above <see cref="HarvestLotCage.MaxCages"/> or already weighed on the sheet.</summary>
    public const string NumberField = "Number";

    /// <summary>MSG-GEN-01 field when a sheet holds <see cref="HarvestLotCage.MaxCages"/> cages already.</summary>
    public const string CagesField = "Cages";

    /// <summary>
    /// The number a new cage takes: the one asked for when it is free, otherwise the lowest free number of the sheet. MSG-GEN-01 on <see cref="NumberField"/> for a number out of range or already weighed, on
    /// <see cref="CagesField"/> when the sheet is full.
    /// </summary>
    public static Result<int> Next(IEnumerable<int> taken, int? asked)
    {
        var used = taken.ToHashSet();
        if (asked is { } number)
        {
            return number is >= 1 and <= HarvestLotCage.MaxCages && !used.Contains(number)
                ? number
                : AppError.Invalid(NumberField, $"Choose a cage from 1 to {HarvestLotCage.MaxCages} that is not weighed yet; correct a weighed cage instead of weighing it again.");
        }

        for (var candidate = 1; candidate <= HarvestLotCage.MaxCages; candidate++)
        {
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        return AppError.Invalid(CagesField, $"A weighing sheet holds at most {HarvestLotCage.MaxCages} cages.");
    }
}
