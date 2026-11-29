using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.Orders;

/// <summary>
/// The line of an order made from a trader's purchase request. A request is in whole cages (decision of 08/11/2026) at a price per kg (owner decision of 29/11/2026): the line is
/// in kg, the base unit of the product, the cages times the estimated kg of one cage (<see cref="KgPerCage"/>), priced at the price per kg of the request, else at the sale price
/// per kg. The kg are an estimate: the kg sold are those weighed at the port, entered on the invoice.
/// </summary>
internal static class SalesOrderRequestLine
{
    /// <summary>The line, or null when the product has no unit to count in (no base unit): such a request cannot be turned into an order line.</summary>
    /// <param name="cages">The cages the Owner accepted, else the cages agreed.</param>
    /// <param name="product">The product with its units and their shared unit loaded.</param>
    /// <param name="averageKgPerCage">The average kg of a cage of the cooperative, used when the product has no Lồng unit.</param>
    /// <param name="pricePerKg">The price per kg of the request; null for the sale price.</param>
    public static SalesOrderDraftLine? Of(Product product, decimal cages, decimal averageKgPerCage, decimal? pricePerKg = null)
    {
        var baseUnit = product.Units.FirstOrDefault(u => u.IsBase);
        return baseUnit is null
            ? null
            : new(product.Id, product.Code, product.Name, baseUnit.UnitId, baseUnit.Code, baseUnit.Unit.Name, EstimatedKg(product, cages, averageKgPerCage), pricePerKg ?? baseUnit.SalePrice);
    }

    /// <summary>The estimated kg of one cage of the product: the factor of its Lồng unit, else the average kg of a cage of the cooperative (harvest settings).</summary>
    public static decimal KgPerCage(Product product, decimal averageKgPerCage) => HarvestLotProductLineService.CageKg(product, averageKgPerCage);

    /// <summary>The estimated kg of <paramref name="cages"/> cages of the product, to the gram.</summary>
    public static decimal EstimatedKg(Product product, decimal cages, decimal averageKgPerCage) => decimal.Round(cages * KgPerCage(product, averageKgPerCage), 3);

    /// <summary>The sale price of one kg of the product (its base unit); null when it has none above 0.</summary>
    public static decimal? ListPricePerKg(Product product) => product.Units.FirstOrDefault(u => u.IsBase) is { SalePrice: > 0m } unit ? unit.SalePrice : null;
}
