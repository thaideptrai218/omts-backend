using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Sales.Products;

/// <summary>One kg quantity a document takes from a product on a harvest lot.</summary>
public sealed record ProductLotTake(Guid ProductId, HarvestLot Lot, decimal Kg);

/// <summary>
/// The weighed kg of a lot are the truth (owner decision 29/11/2026): a sale or a disposal never takes more of a product off a lot than the product ledger holds there. Only lots split into the product write
/// ledger rows, so only those are checked; a lot recorded before products holds no stock to check against.
/// </summary>
public sealed class ProductLotStockGuard(IProductStockRepository stock)
{
    /// <summary>
    /// MSG-SALE-25 naming the first lot whose product would go below zero, null when every take fits.
    /// </summary>
    /// <param name="takes">What the document takes, as it will be saved.</param>
    /// <param name="givenBack">What the same document took before and gives back in this save (an edit of a saved invoice or disposal): it is available again.</param>
    /// <remarks>
    /// A take that only keeps or lowers what the document already took is never refused, so a lot oversold before this rule can still have its documents corrected downwards.
    /// </remarks>
    public async Task<AppError?> EnsureAvailableAsync(IEnumerable<ProductLotTake> takes, IEnumerable<(Guid ProductId, Guid LotId, decimal Kg)> givenBack, CancellationToken cancellationToken)
    {
        var wanted = takes.Where(t => t.Lot.ProductLines.Any(p => p.ProductId == t.ProductId))
            .GroupBy(t => (t.ProductId, LotId: t.Lot.Id))
            .Select(g => (g.Key, Lot: g.First().Lot, Kg: g.Sum(t => t.Kg)))
            .ToList();
        if (wanted.Count == 0)
        {
            return null;
        }

        var back = givenBack.GroupBy(b => (b.ProductId, b.LotId)).ToDictionary(g => g.Key, g => g.Sum(b => b.Kg));
        var balances = await stock.LotBalancesAsync(wanted.Select(w => w.Key.ProductId).Distinct().ToList(), wanted.Select(w => w.Key.LotId).Distinct().ToList(), cancellationToken);
        foreach (var (key, lot, kg) in wanted)
        {
            var own = back.GetValueOrDefault(key);
            var available = balances.GetValueOrDefault(key) + own;
            if (kg > available && kg > own)
            {
                return AppError.Conflict(UserMessages.HarvestLotNotEnoughKg(lot.LotCode, Math.Max(0m, available), kg));
            }
        }

        return null;
    }
}
