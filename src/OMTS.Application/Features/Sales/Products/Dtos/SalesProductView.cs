namespace OMTS.Application.Features.Sales.Products.Dtos;

/// <summary>A product a trader picks from (SALE-01 step 1: no price).</summary>
/// <param name="KgPerCage">The estimated kg of one cage of it (the factor of its Lồng unit, else the average kg of a cage of the cooperative), for the trader to see what the cages come to (owner decision of 29/11/2026).</param>
public sealed record SalesProductView(Guid Id, string Code, string Name, string? Description, bool InUse, bool AvailableForPurchase, string RowVersion, decimal? KgPerCage = null);
