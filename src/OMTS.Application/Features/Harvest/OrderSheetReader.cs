using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Harvest;

/// <summary>The kg of one product on a sheet's last completed weighing.</summary>
public sealed record OrderSheetProductKg(Guid ProductId, string ProductCode, string ProductName, decimal Kg);

/// <summary>
/// A weighing sheet of an order as the invoice editor, the harvest plan and the order show it. <paramref name="Stage"/> is null for a sheet that has no trader; <paramref name="WeighedKg"/> and <paramref name="WeighedAt"/> are null
/// until the sheet is completed; <paramref name="Products"/> lists the products with kg above 0 (empty for a lot recorded before products); <paramref name="InvoiceCode"/> is the invoice that stands on the sheet, if any.
/// <paramref name="CanInvoice"/>: the sheet is ready for an invoice of its order now (the order and the lot are open, the sheet is completed, unchanged, agreed when it has a trader, and on no invoice).
/// </summary>
public sealed record OrderSheetView(
    Guid SheetId, string SheetCode, Guid LotId, string LotCode, Guid ZoneId, string ZoneCode, DateTimeOffset HarvestedAt, DateTimeOffset? WeighedAt, int CageCount, decimal? WeighedKg,
    IReadOnlyList<OrderSheetProductKg> Products, LotWeighingStage? Stage, string? InvoiceCode, bool CanInvoice);

/// <summary>A sheet with its order and the harvest plan its lot was recorded from (null outside a plan).</summary>
public sealed record OrderSheetEntry(SalesOrder Order, Guid? PlanId, OrderSheetView View);

/// <summary>Reads the weighing sheets of orders, with the invoice that stands on each, for the views that show them.</summary>
public sealed class OrderSheetReader(IHarvestLotRepository lots)
{
    /// <param name="orderIds">Only the sheets of these orders; null for any.</param>
    /// <param name="planIds">Only the sheets of lots recorded from these harvest plans; null for any.</param>
    public async Task<IReadOnlyList<OrderSheetEntry>> ReadAsync(IReadOnlyCollection<Guid>? orderIds, IReadOnlyCollection<Guid>? planIds, CancellationToken cancellationToken)
    {
        var sheets = await lots.SheetsOfOrdersAsync(orderIds, planIds, cancellationToken);
        var invoiceOf = (await lots.SheetInvoiceLinesAsync([.. sheets.Select(s => s.Id)], cancellationToken))
            .GroupBy(l => l.SheetId).ToDictionary(g => g.Key, g => g.Select(l => l.InvoiceCode).Min(StringComparer.Ordinal));
        return [.. sheets.OrderBy(s => s.Lot.LotCode, StringComparer.Ordinal).ThenBy(s => s.Number).Select(s => new OrderSheetEntry(s.SalesOrder!, s.Lot.HarvestPlanLine?.PlanId, ViewOf(s, invoiceOf.GetValueOrDefault(s.Id))))];
    }

    /// <summary>The view of a sheet read with its lot (raft and zone, product lines), cages, reports and order with its customer.</summary>
    internal static OrderSheetView ViewOf(HarvestLotWeighingSheet sheet, string? invoiceCode)
    {
        var lot = sheet.Lot;
        var hasTrader = SheetOrderFacts.TraderAccountOf(sheet) is not null;
        var ready = sheet.WeighedKg is > 0m && !LotWeighingSheetBuilder.NeedsCompleting(lot, sheet) && (!hasTrader || sheet.IsWeighingAgreed);
        var products = lot.ProductLines.OrderBy(l => l.LineNumber)
            .Select(l => new OrderSheetProductKg(l.ProductId, l.Product?.Code ?? string.Empty, l.Product?.Name ?? string.Empty, HarvestLotReserve.SheetKgOf(lot, sheet, l.ProductId)))
            .Where(p => p.Kg > 0m).ToList();
        return new OrderSheetView(
            sheet.Id, sheet.Code, lot.Id, lot.LotCode, lot.Raft.ZoneId, lot.Raft.Zone.Code, lot.HarvestedAt, sheet.WeighedAt, sheet.Cages.Count, sheet.WeighedKg, products,
            hasTrader ? LotWeighingRounds.Stage(lot, sheet) : null, invoiceCode,
            ready && invoiceCode is null && lot.IsForSale && sheet.SalesOrder is { } order && SalesOrderRules.IsOpen(order.StatusId));
    }
}
