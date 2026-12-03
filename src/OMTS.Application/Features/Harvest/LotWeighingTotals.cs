using OMTS.Application.Common;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The weighing of a lot is the sum of its completed weighing sheets: the lot's weighed kg, the kg of its product line, and the time and person of its latest completion. A sheet that was never completed adds nothing,
/// and a sheet whose cages changed since its completion still counts its last completed kg until it is completed again.
/// </summary>
public static class LotWeighingTotals
{
    /// <summary>The lot's weighed kg: null while no sheet is completed.</summary>
    public static decimal? KgOf(HarvestLot lot) => lot.Sheets.Any(s => s.WeighedKg is not null) ? lot.Sheets.Sum(s => s.WeighedKg ?? 0m) : null;

    /// <summary>
    /// The weighed kg of each product line by line number. A lot holds one product line, which takes the whole of the sheets' kg; an older lot with several lines has one sheet, and each line takes the sum of that
    /// sheet's cages of its product, as the sheet was completed.
    /// </summary>
    public static IReadOnlyDictionary<int, decimal> KgByLine(HarvestLot lot)
    {
        if (lot.ProductLines.Count == 1)
        {
            return new Dictionary<int, decimal> { [lot.ProductLines.First().LineNumber] = KgOf(lot) ?? 0m };
        }

        var sheet = lot.Sheets.FirstOrDefault(s => s.WeighedKg is not null);
        return lot.ProductLines.ToDictionary(l => l.LineNumber, l => sheet?.Cages.Where(c => c.ProductId == l.ProductId).Sum(c => c.Kg) ?? 0m);
    }

    /// <summary>Sets the lot's weighed kg, time, business date and weigher from its sheets: the latest completion gives the time and the person.</summary>
    public static void Apply(HarvestLot lot)
    {
        lot.WeighedKg = KgOf(lot);
        var latest = lot.Sheets.Where(s => s.WeighedAt is not null).OrderByDescending(s => s.WeighedAt).ThenByDescending(s => s.Number).FirstOrDefault();
        lot.WeighedAt = latest?.WeighedAt;
        lot.WeighedOn = latest?.WeighedAt is { } at ? BusinessClock.ToBusinessDate(at) : null;
        lot.WeighedByAccountId = latest?.WeighedByAccountId;
    }
}
