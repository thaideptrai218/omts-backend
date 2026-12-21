using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// Owner decision of 22/12/2026: a purchase request may be sold from weighed lots that still hold its product (kg left over, or that came back) instead of a new harvest. The Owner
/// chooses the lots when accepting. The kg are checked, not reserved: the invoice checks them again when it takes them.
/// </summary>
public sealed class PurchaseRequestLotStock(HarvestLotForSaleService lotsForSale, IProductRepository products, ICooperativeRepository cooperatives)
{
    /// <summary>The field a refusal names.</summary>
    public const string LotsField = "Harvest lots";

    /// <summary>The codes of the chosen lots when they are for sale and their free kg of the product cover the estimated kg of the cages; else 400 MSG-GEN-01 on <see cref="LotsField"/>.</summary>
    public async Task<Result<IReadOnlyList<string>>> CheckAsync(PurchaseRequest request, int cages, IReadOnlyList<Guid> lotIds, CancellationToken cancellationToken)
    {
        var forSale = await lotsForSale.ListAsync(null, null, cancellationToken);
        if (!forSale.IsSuccess)
        {
            return forSale.Error!;
        }

        var product = (await products.GetByIdsAsync([request.ProductId], cancellationToken)).FirstOrDefault();
        var cooperative = await cooperatives.GetCurrentAsync(cancellationToken);
        if (product is null || cooperative is null)
        {
            return AppError.Invalid(LotsField, "The kg of the request cannot be estimated.");
        }

        return Check(forSale.Value!.Lots, request.ProductId, lotIds, SalesOrderRequestLine.EstimatedKg(product, cages, cooperative.AverageKgPerCage));
    }

    internal static Result<IReadOnlyList<string>> Check(IReadOnlyList<HarvestLotForSale> forSale, Guid productId, IReadOnlyList<Guid> lotIds, decimal neededKg)
    {
        var chosen = lotIds.Distinct().ToList();
        var free = forSale.Where(l => chosen.Contains(l.Id))
            .Select(l => (l.LotCode, Kg: l.Products.Where(p => p.ProductId == productId).Sum(p => p.FreeKg)))
            .Where(l => l.Kg > 0m).ToList();
        if (free.Count != chosen.Count)
        {
            return AppError.Invalid(LotsField, "A chosen lot is not for sale or has no free kg of the product.");
        }

        return free.Sum(l => l.Kg) < neededKg
            ? AppError.Invalid(LotsField, "The chosen lots do not hold enough free kg for the accepted cages.")
            : Result<IReadOnlyList<string>>.Success([.. free.Select(l => l.LotCode)]);
    }
}
