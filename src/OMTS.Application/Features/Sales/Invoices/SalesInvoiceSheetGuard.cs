using System.Globalization;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Models;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.Invoices;

/// <summary>The lines an invoice is saved with and what they are checked against: the lots read with their product lines, the order of the invoice, and the invoice itself when it is edited.</summary>
/// <param name="Invoice">The invoice as saved, with its lines, when it is edited: what it took before is available again and its own lines never hold it back.</param>
internal sealed record InvoiceLotCheck(IReadOnlyList<SalesInvoiceLineEntries> Lines, IReadOnlyDictionary<Guid, HarvestLot> Lots, Guid? OrderId, SalesInvoice? Invoice = null);

/// <summary>
/// The rules between an invoice and the weighing sheets of its lots, in one place for every writer of invoice lines (new invoice, edit, sale saved from its transfer): a line that names a sheet sells that sheet's kg
/// of the product and no other (the sheet is for the invoice's order, completed, unchanged since, agreed by its trader when it has one, on no other invoice that stands); a line that names none sells free stock, which is
/// what the lot holds less the kg reserved for the orders of its sheets (<see cref="HarvestLotReserve"/>). Over or under the quantity of the order is never refused. The weighed kg are the truth (owner decisions of
/// 29/11 and 03/12/2026): a lot is invoiced only once weighed, and no line takes more than is free. What an invoice took before is available again when it is edited, and a take that keeps or lowers what the invoice already took is never refused.
/// </summary>
public sealed class SalesInvoiceSheetGuard(IHarvestLotRepository lots, IProductStockRepository stock, IHarvestLotSalesQuery sales)
{
    /// <summary>The reason of the 409 MSG-GEN-09 when the free kg of a lot are not enough because the rest is held for the order of a sheet.</summary>
    public const string ForAnotherOrderReason = "LOT_FOR_ANOTHER_ORDER";

    public const string NotCompletedReason = "WEIGHING_NOT_COMPLETED";
    public const string NotAgreedReason = "WEIGHING_NOT_AGREED";
    public const string NotClosedReason = "WEIGHING_NOT_CLOSED";

    /// <summary>The first refusal of the lines, or null when the invoice may be saved; sheets are checked before the weighing of the lots and the kg left.</summary>
    internal async Task<AppError?> EnsureAsync(InvoiceLotCheck check, CancellationToken cancellationToken)
    {
        var lotIds = check.Lines.Select(l => l.LotId).Distinct().ToList();
        var sheets = await lots.SheetsOfLotsAsync(lotIds, cancellationToken);
        var onInvoices = await lots.SheetInvoiceLinesAsync([.. sheets.Select(s => s.Id)], cancellationToken);
        if (CheckSheets(check, sheets, onInvoices) is { } refused)
        {
            return refused;
        }

        // The weighed kg are the truth: a lot is invoiced only once weighed.
        if (lotIds.Select(id => check.Lots[id]).FirstOrDefault(l => l.WeighedKg is null) is { } unweighed)
        {
            return AppError.Conflict(UserMessages.HarvestLotNotWeighed(unweighed.LotCode));
        }

        return CheckStock(check, sheets, onInvoices, await LeftKgAsync(check, cancellationToken));
    }

    /// <summary>The kg left of each stock a line takes from: the product's ledger balance on a lot split per product, the lot's remaining kg on a lot recorded before products (key product null).</summary>
    private async Task<IReadOnlyDictionary<(Guid LotId, Guid? ProductId), decimal>> LeftKgAsync(InvoiceLotCheck check, CancellationToken cancellationToken)
    {
        var left = new Dictionary<(Guid, Guid?), decimal>();
        var split = check.Lines.Where(l => check.Lots[l.LotId].ProductLines.Count > 0).ToList();
        if (split.Count > 0)
        {
            var balances = await stock.LotBalancesAsync([.. split.Select(l => l.ProductId).Distinct()], [.. split.Select(l => l.LotId).Distinct()], cancellationToken);
            foreach (var ((productId, lotId), kg) in balances)
            {
                left[(lotId, productId)] = kg;
            }
        }

        var whole = check.Lines.Select(l => check.Lots[l.LotId]).Where(l => l.ProductLines.Count == 0).DistinctBy(l => l.Id).ToList();
        if (whole.Count > 0)
        {
            var figures = await sales.FiguresAsync([.. whole.Select(l => l.Id)], cancellationToken);
            foreach (var lot in whole)
            {
                left[(lot.Id, null)] = HarvestLotFigures.Of(lot, figures.GetValueOrDefault(lot.Id, LotSalesFigures.None)).RemainingKg;
            }
        }

        return left;
    }

    /// <summary>
    /// The rules of the lines that name a sheet, line by line: 400 on <c>Line n weighing sheet</c> for a sheet that is not one of the lot, not for the order of the invoice or already on another line; 409 <see cref="HarvestSheetLoader.InvoicedReason"/> for
    /// a sheet on another invoice that stands; 409 <see cref="NotCompletedReason"/> for a sheet never completed or with cages changed since; for a sheet of a trader that is not closed, 409 <see cref="NotAgreedReason"/> when the trader has not agreed, else <see cref="NotClosedReason"/>; 400 on <c>Line n kg</c>
    /// for kg other than the sheet's. A line that names none is refused while a sheet of its lot without an order has cages changed since it was completed, as the free stock is about to change.
    /// </summary>
    internal static AppError? CheckSheets(InvoiceLotCheck check, IReadOnlyList<HarvestLotWeighingSheet> sheets, IReadOnlyList<SheetInvoiceLine> onInvoices)
    {
        var taken = new HashSet<(Guid SheetId, Guid? ProductId)>();
        foreach (var line in check.Lines)
        {
            var lot = check.Lots[line.LotId];
            if (line.SheetId is not { } sheetId)
            {
                // A lot already on the saved invoice keeps its place when the invoice is edited.
                var onSavedInvoice = check.Invoice?.Lines.Any(l => l.HarvestLotId == lot.Id) == true;
                if (!onSavedInvoice
                    && sheets.Where(s => s.LotId == lot.Id && s.SalesOrderId is null && s.WeighedKg is not null && LotWeighingSheetBuilder.NeedsCompleting(lot, s)).MinBy(s => s.Code, StringComparer.Ordinal) is { } changed)
                {
                    return NotCompleted(lot, changed);
                }

                continue;
            }

            var field = $"Line {line.LineNumber} weighing sheet";
            if (sheets.FirstOrDefault(s => s.Id == sheetId && s.LotId == lot.Id) is not { } sheet)
            {
                return AppError.Invalid(field, "It is not a weighing sheet of the harvest lot.");
            }

            if (sheet.SalesOrderId is null || sheet.SalesOrderId != check.OrderId)
            {
                return AppError.Invalid(field, "It is not a weighing sheet of the order of the invoice.");
            }

            if (!taken.Add((sheet.Id, HarvestLotReserve.StockProduct(lot, line.ProductId))))
            {
                return AppError.Invalid(field, "It is already on another line for the same product.");
            }

            if (onInvoices.FirstOrDefault(l => l.SheetId == sheet.Id && l.InvoiceId != check.Invoice?.Id) is { } other)
            {
                return AlreadyInvoiced(sheet, other.InvoiceCode);
            }

            // A line the invoice already has from this sheet stays as it was saved: the sheet cannot change while it is invoiced, and an invoice made before the checks (or linked to its sheet by the migration, with the kg it
            // was typed with) can still be edited. Only another kg must be the kg of the sheet.
            var kept = check.Invoice?.Lines.FirstOrDefault(l => l.WeighingSheetId == sheet.Id && l.ProductId == line.ProductId);
            if (kept is null && (sheet.WeighedKg is null || LotWeighingSheetBuilder.NeedsCompleting(lot, sheet)))
            {
                return NotCompleted(lot, sheet);
            }

            if (kept is null && SheetOrderFacts.TraderAccountOf(sheet) is not null && !sheet.IsWeighingClosed)
            {
                var (state, reason) = sheet.IsWeighingAgreed ? ("awaiting the closing of its weighing", NotClosedReason) : ("awaiting the trader's agreement on its weighing", NotAgreedReason);
                return new AppError(
                    ErrorKind.Conflict,
                    UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", state),
                    new Dictionary<string, object?> { ["reasonCode"] = reason, ["lotCode"] = lot.LotCode, ["sheetCode"] = sheet.Code });
            }

            var sheetKg = HarvestLotReserve.SheetKgOf(lot, sheet, HarvestLotReserve.StockProduct(lot, line.ProductId));
            if (line.Kg != sheetKg && line.Kg != kept?.Kg)
            {
                return AppError.Invalid($"Line {line.LineNumber} kg", $"The kg of a line from weighing sheet {sheet.Code} are the kg of the sheet: {Kg(sheetKg)} kg.");
            }
        }

        return null;
    }

    /// <summary>
    /// MSG-SALE-25 naming the first lot whose stock would go below zero, or 409 <see cref="ForAnotherOrderReason"/> when it would go below the kg reserved for the orders of its sheets. The reserve is worked out as the
    /// invoice will leave it: a line linked to a sheet takes its kg out of the reserve of that sheet, so selling a sheet's own kg never counts against it.
    /// </summary>
    internal static AppError? CheckStock(
        InvoiceLotCheck check, IReadOnlyList<HarvestLotWeighingSheet> sheets, IReadOnlyList<SheetInvoiceLine> onInvoices, IReadOnlyDictionary<(Guid LotId, Guid? ProductId), decimal> leftKg)
    {
        var others = onInvoices.Where(l => l.InvoiceId != check.Invoice?.Id).ToList();
        var groups = check.Lines
            .Where(l => check.Lots[l.LotId] is { ProductLines.Count: 0 } || check.Lots[l.LotId].ProductLines.Any(p => p.ProductId == l.ProductId))
            .GroupBy(l => (l.LotId, Product: HarvestLotReserve.StockProduct(check.Lots[l.LotId], l.ProductId)));
        foreach (var group in groups)
        {
            var lot = check.Lots[group.Key.LotId];
            var take = group.Sum(l => l.Kg);
            var own = (check.Invoice?.Lines ?? []).Where(b => b.HarvestLotId == lot.Id && HarvestLotReserve.StockProduct(lot, b.ProductId) == group.Key.Product).Sum(b => b.Kg);
            var available = leftKg.GetValueOrDefault((lot.Id, group.Key.Product)) + own;
            // A take that only keeps or lowers what the invoice already took is never refused, so a lot oversold before can still have its invoices corrected downwards.
            if (take <= own)
            {
                continue;
            }

            if (take > available)
            {
                return AppError.Conflict(UserMessages.HarvestLotNotEnoughKg(lot.LotCode, Math.Max(0m, available), take));
            }

            var linked = group.Where(l => l.SheetId is not null).Select(l => new SheetInvoiceLine(l.SheetId!.Value, l.ProductId, l.Kg, check.Invoice?.Id ?? Guid.Empty, string.Empty));
            var claims = HarvestLotReserve.ClaimsOf(lot, sheets, group.Key.Product, others.Concat(linked));
            var reserved = HarvestLotReserve.Reserved(claims);
            if (take + reserved > available)
            {
                return HeldForAnotherOrder(lot, check.OrderId, sheets, claims, HarvestLotReserve.FreeKg(available, reserved), take);
            }
        }

        return null;
    }

    private static AppError HeldForAnotherOrder(HarvestLot lot, Guid? orderId, IReadOnlyList<HarvestLotWeighingSheet> sheets, IReadOnlyList<SheetClaim> claims, decimal freeKg, decimal requestedKg)
    {
        // The order that holds the kg back: one other than the order of the invoice when there is one, else the order's own sheets (to be sold from the sheet).
        var holding = claims.Where(c => c.ForOpenOrder && c.Kg > c.InvoicedKg)
            .Select(c => sheets.First(s => s.Id == c.SheetId).SalesOrder)
            .OfType<SalesOrder>()
            .OrderBy(o => o.Id == orderId).ThenBy(o => o.Code, StringComparer.Ordinal)
            .First();
        return new AppError(
            ErrorKind.Conflict,
            UserMessages.HarvestRefused($"Lô {lot.LotCode} chỉ còn {Kg(freeKg)} kg bán tự do, không lấy được {Kg(requestedKg)} kg: phần còn lại đang giữ cho đơn {holding.Code}."),
            new Dictionary<string, object?>
            {
                ["reasonCode"] = ForAnotherOrderReason, ["lotCode"] = lot.LotCode, ["orderCode"] = holding.Code, ["freeKg"] = freeKg, ["requestedKg"] = requestedKg,
            });
    }

    private static AppError NotCompleted(HarvestLot lot, HarvestLotWeighingSheet sheet) => new(
        ErrorKind.Conflict,
        UserMessages.HarvestRefused(
            sheet.WeighedKg is null
                ? $"Phiếu cân {sheet.Code} chưa hoàn tất cân. Hãy hoàn tất phiếu cân trước khi lập hóa đơn."
                : $"Phiếu cân {sheet.Code} có lồng đã sửa sau lần cân gần nhất. Hãy hoàn tất phiếu cân lại trước khi lập hóa đơn."),
        new Dictionary<string, object?> { ["reasonCode"] = NotCompletedReason, ["lotCode"] = lot.LotCode, ["sheetCode"] = sheet.Code });

    private static AppError AlreadyInvoiced(HarvestLotWeighingSheet sheet, string invoiceCode) => new(
        ErrorKind.Conflict,
        UserMessages.HarvestRefused($"Phiếu cân {sheet.Code} đã có hóa đơn {invoiceCode}."),
        new Dictionary<string, object?> { ["reasonCode"] = HarvestSheetLoader.InvoicedReason, ["sheetCode"] = sheet.Code, ["invoiceCode"] = invoiceCode });

    private static string Kg(decimal kg) => kg.ToString("0.###", CultureInfo.InvariantCulture);
}
