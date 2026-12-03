using OMTS.Application.Common.Models;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>What a sheet holds back of its lot: <paramref name="Kg"/> weighed on it and <paramref name="InvoicedKg"/> already sold from it by invoice lines linked to it.</summary>
/// <param name="ForOpenOrder">The sheet is for an order still open (Draft or Delivering): its kg are held for that order. A sheet without an order is free stock, and once the order is over what is left of the sheet may be sold to any order.</param>
public sealed record SheetClaim(Guid SheetId, bool ForOpenOrder, decimal Kg, decimal InvoicedKg);

/// <summary>
/// The kg of a lot held for the orders of its sheets (owner decision of 03/12/2026): the kg of a sheet that has an order stay reserved for it until an invoice line linked to the sheet sells them, the order is
/// changed or removed on the sheet, or the order is over (Completed: an older invoice of the order may have sold fewer kg than the sheet weighed, and what is left is free stock again as before sheets). The free kg of a lot, per product, are what the ledger says it holds (lot kg less sold) less what is reserved. The lot's sheets are read with their cages and order.
/// </summary>
public static class HarvestLotReserve
{
    /// <summary>The kg reserved: for each sheet for an open order, what it weighed less what the invoice lines linked to it sold (never below 0).</summary>
    public static decimal Reserved(IEnumerable<SheetClaim> claims) => claims.Where(c => c.ForOpenOrder).Sum(c => Math.Max(0m, c.Kg - c.InvoicedKg));

    /// <summary>The kg a sale may take: what the lot holds less what is reserved, never below 0.</summary>
    public static decimal FreeKg(decimal leftKg, decimal reservedKg) => Math.Max(0m, leftKg - reservedKg);

    /// <summary>
    /// The product a lot's stock is counted by: the product itself for a lot split per product, null for a lot recorded before products (its kg are one stock).
    /// </summary>
    public static Guid? StockProduct(HarvestLot lot, Guid productId) => lot.ProductLines.Count > 0 ? productId : null;

    /// <summary>
    /// The kg of the sheet's last completed weighing for a product; 0 while the sheet was never completed. A lot with one line puts all the kg on that line, an older lot with several lines has one sheet and each line
    /// takes its cages; <paramref name="productId"/> null (or a lot with no lines) is the whole sheet.
    /// </summary>
    public static decimal SheetKgOf(HarvestLot lot, HarvestLotWeighingSheet sheet, Guid? productId)
    {
        if (sheet.WeighedKg is not { } weighed)
        {
            return 0m;
        }

        if (productId is null || lot.ProductLines.Count == 0)
        {
            return weighed;
        }

        return lot.ProductLines.Count == 1
            ? lot.ProductLines.First().ProductId == productId ? weighed : 0m
            : sheet.Cages.Where(c => c.ProductId == productId).Sum(c => c.Kg);
    }

    /// <summary>The claim of each sheet of the lot on a product (null: the whole lot), counting the kg the invoice lines linked to the sheet sold of it.</summary>
    public static IReadOnlyList<SheetClaim> ClaimsOf(HarvestLot lot, IEnumerable<HarvestLotWeighingSheet> sheets, Guid? productId, IEnumerable<SheetInvoiceLine> invoiceLines)
    {
        var lines = invoiceLines.ToList();
        return [.. sheets.Where(s => s.LotId == lot.Id).Select(s => new SheetClaim(
            s.Id, s.SalesOrder is { } order && SalesOrderRules.IsOpen(order.StatusId), SheetKgOf(lot, s, productId),
            lines.Where(l => l.SheetId == s.Id && (productId is null || l.ProductId == productId)).Sum(l => l.Kg)))];
    }

    /// <summary>The kg of the lot reserved for the orders of its sheets, for a product (null: the whole lot).</summary>
    public static decimal ReservedKg(HarvestLot lot, IEnumerable<HarvestLotWeighingSheet> sheets, Guid? productId, IEnumerable<SheetInvoiceLine> invoiceLines) =>
        Reserved(ClaimsOf(lot, sheets, productId, invoiceLines));
}
