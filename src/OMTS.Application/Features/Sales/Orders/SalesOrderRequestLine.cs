using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.Orders;

/// <summary>
/// The line of an order made from a trader's purchase request. A request is in whole cages (decision of 08/11/2026), and an order counts a product in one of its units: the cages go on the Lồng unit
/// of the product when it has one; otherwise the line is in kg, the cages times the average kg per cage of the cooperative. The price is the sale price of that unit, or on the
/// Lồng unit the price per cage the request agreed (owner decision of 29/11/2026). A line in kg keeps the sale price per kg: a price per cage is not turned into one.
/// </summary>
internal static class SalesOrderRequestLine
{
    /// <summary>The line, or null when the product has no unit to count in (no base unit): such a request cannot be turned into an order line.</summary>
    /// <param name="cages">The cages the Owner accepted, else the cages asked.</param>
    /// <param name="product">The product with its units and their shared unit loaded.</param>
    /// <param name="pricePerCage">The price per cage of the request; null for the sale price.</param>
    public static SalesOrderDraftLine? Of(Product product, decimal cages, decimal kgPerCage, decimal? pricePerCage = null)
    {
        var cageUnit = CageUnit(product);
        if (cageUnit is not null)
        {
            return Line(product, cageUnit, cages, pricePerCage ?? cageUnit.SalePrice);
        }

        var baseUnit = product.Units.FirstOrDefault(u => u.IsBase);
        return baseUnit is null ? null : Line(product, baseUnit, decimal.Round(cages * kgPerCage, 3), baseUnit.SalePrice);
    }

    /// <summary>The sale price of one cage of the product (its Lồng unit); null when the product is not sold in cages or has no price for them.</summary>
    public static decimal? ListPricePerCage(Product product) => CageUnit(product) is { SalePrice: > 0m } unit ? unit.SalePrice : null;

    private static ProductUnit? CageUnit(Product product) => product.Units.FirstOrDefault(u => !u.IsBase && HarvestLotProductLineService.IsCageUnit(u.Unit.Name));

    private static SalesOrderDraftLine Line(Product product, ProductUnit unit, decimal quantity, decimal price) =>
        new(product.Id, product.Code, product.Name, unit.UnitId, unit.Code, unit.Unit.Name, quantity, price);
}
