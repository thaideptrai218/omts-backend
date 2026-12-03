using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The lots for sale (Open or Reopened, BR-HARVEST-04): the list SALE-05 chooses from, in the zones the caller can access, and the count of the operations dashboard. A lot of a closed
/// cycle or a discontinued raft is still for sale, as BR-CYCLE-04 locks cultivation records, not sales. §I.4.4: the Owner and Zone Managers, not an Accountant. The kg free to sell are what a lot holds less the kg reserved
/// for the orders of its weighing sheets (<see cref="HarvestLotReserve"/>); for an order, its own sheets are listed apart.
/// </summary>
public sealed class HarvestLotForSaleService(
    IHarvestLotRepository lots, IHarvestLotSalesQuery sales, IProductStockRepository productStock, IHarvestPlanRepository harvestPlans, OrderSheetReader orderSheets, ZoneAccessGuard zoneAccess, IStatusCatalog statusCatalog)
{
    /// <param name="zoneId">One zone the caller can access, or null for all of them.</param>
    /// <param name="salesOrderId">
    /// The order the lots are chosen for: the lots recorded from a harvest plan that serves it are Suggested and come first, the lots whose kg are all held for other orders (no free kg and no sheet of this order) are left out,
    /// and the sheets of the order are answered in <see cref="HarvestLotsForSale.OrderSheets"/>.
    /// </param>
    public async Task<Result<HarvestLotsForSale>> ListAsync(Guid? zoneId, Guid? salesOrderId, CancellationToken cancellationToken)
    {
        var zones = await zoneAccess.PermittedZonesAsync(PermissionFunctions.Harvests, PermissionAction.View, cancellationToken);
        if (zones.IsEmpty || (zoneId is { } chosen && !zones.Allows(chosen)))
        {
            return AppError.Forbidden;
        }

        var forSale = await lots.ListForSaleAsync(ZoneIds(zones, zoneId), cancellationToken);
        var sheets = await lots.SheetsOfLotsAsync(forSale.Select(l => l.Id).ToList(), cancellationToken);
        var onInvoices = await lots.SheetInvoiceLinesAsync(sheets.Select(s => s.Id).ToList(), cancellationToken);
        var figures = await sales.FiguresAsync(forSale.Select(l => l.Id).ToList(), cancellationToken);
        // The kg left of each product on each lot, from the product ledger: a lot recorded before products has no lines and lists none.
        var balances = await productStock.LotBalancesAsync(
            forSale.SelectMany(l => l.ProductLines).Select(p => p.ProductId).Distinct().ToList(), forSale.Where(l => l.ProductLines.Count > 0).Select(l => l.Id).ToList(), cancellationToken);
        var planOf = (await harvestPlans.PlansOfLotsAsync(forSale.Select(l => l.Id).ToList(), cancellationToken)).ToDictionary(p => p.LotId);
        var views = forSale.Select(l =>
            {
                var remaining = HarvestLotFigures.Of(l, figures[l.Id]).RemainingKg;
                return new HarvestLotForSale(
                    l.Id,
                    l.LotCode,
                    l.RaftId,
                    l.Raft.Code,
                    l.Raft.ZoneId,
                    l.Raft.Zone.Code,
                    l.Raft.Zone.Name,
                    l.HarvestDate,
                    remaining,
                    l.StatusId,
                    statusCatalog.DisplayNameOf(l.StatusId),
                    l.OriginState,
                    l.OriginState == HarvestLotOriginState.Withdrawn ? l.WithdrawnAt : null,
                    l.ProductLines.OrderBy(p => p.LineNumber)
                        .Select(p => new HarvestLotProductStock(
                            p.ProductId, p.Product.Code, p.Product.Name, p.WeighedKg ?? p.Kg, balances.GetValueOrDefault((p.ProductId, l.Id)),
                            HarvestLotReserve.FreeKg(balances.GetValueOrDefault((p.ProductId, l.Id)), HarvestLotReserve.ReservedKg(l, sheets, p.ProductId, onInvoices)))).ToList(),
                    planOf.GetValueOrDefault(l.Id)?.PlanCode,
                    salesOrderId is { } orderId && planOf.GetValueOrDefault(l.Id) is { } plan && plan.OrderIds.Contains(orderId),
                    HarvestLotReserve.FreeKg(remaining, HarvestLotReserve.ReservedKg(l, sheets, null, onInvoices)));
            })
            // A lot with all its kg held for other orders is no use to this one, unless the order has a sheet on it.
            .Where(v => salesOrderId is not { } orderOf || v.FreeKg > 0m || sheets.Any(s => s.LotId == v.Id && s.SalesOrderId == orderOf))
            // The sort is stable: the suggested lots first, the latest harvest first inside each group as the repository lists them.
            .OrderByDescending(v => v.Suggested).ToList();
        var empty = views.Count == 0 ? UserMessages.NoDataForFilters(zoneId is null ? "zones" : "zone") : null;
        // The weighing sheets of the order are the Cooperative Owner's (owner decision of 03/12/2026).
        var ofOrder = salesOrderId is { } order && await zoneAccess.IsCooperativeOwnerAsync(cancellationToken)
            ? (await orderSheets.ReadAsync([order], null, cancellationToken)).Select(e => e.View).Where(v => zoneId is null || v.ZoneId == zoneId).ToList()
            : [];
        return new HarvestLotsForSale(views, empty?.Text, empty?.Code, ofOrder);
    }

    /// <summary>BR-FARM-10: the lots open for sale now, of one zone or of every zone. For the Owner alone (FARM-06): the caller has checked that.</summary>
    public async Task<HarvestLotForSaleCount> CountAsync(Guid? zoneId, CancellationToken cancellationToken) =>
        new(zoneId, await lots.CountForSaleAsync(zoneId, cancellationToken));

    private static IReadOnlyCollection<Guid>? ZoneIds(PermittedZones zones, Guid? zoneId) =>
        zoneId is { } chosen ? [chosen] : zones.AllZones ? null : zones.ZoneIds.ToList();
}
