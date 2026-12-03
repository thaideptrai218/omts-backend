using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// Makes the weighing sheets of a lot. A lot recorded from a harvest plan gets one sheet per order of the plan that is not cancelled, by order code; a lot outside a plan, or of a plan with no order, gets one sheet
/// without an order. A lot that has order sheets gets its sheet without an order later, the first time cages are weighed for no order (<see cref="HarvestLotSheetService"/>).
/// </summary>
public static class LotSheetFactory
{
    /// <summary>Adds the first sheets to a lot being recorded and returns them; the lot must not be tracked yet, so they are saved with it.</summary>
    public static IReadOnlyList<HarvestLotWeighingSheet> ForNewLot(HarvestLot lot, IEnumerable<SalesOrder> planOrders)
    {
        var orders = planOrders.Where(o => o.StatusId != StatusIds.SalesOrder.Cancelled).DistinctBy(o => o.Id).OrderBy(o => o.Code, StringComparer.Ordinal).ToList();
        var made = new List<HarvestLotWeighingSheet>();
        if (orders.Count == 0)
        {
            made.Add(Next(lot, null));
        }

        foreach (var order in orders)
        {
            made.Add(Next(lot, order));
        }

        return made;
    }

    /// <summary>Adds the next sheet of the lot, numbered after the highest number the lot has had; <paramref name="order"/> null for a sheet without an order.</summary>
    public static HarvestLotWeighingSheet Next(HarvestLot lot, SalesOrder? order)
    {
        var number = lot.Sheets.Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;
        var sheet = new HarvestLotWeighingSheet
        {
            LotId = lot.Id,
            Lot = lot,
            Number = number,
            Code = HarvestLotWeighingSheet.CodeOf(lot.LotCode, number),
            SalesOrderId = order?.Id,
            SalesOrder = order,
        };
        lot.Sheets.Add(sheet);
        return sheet;
    }
}
