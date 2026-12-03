namespace OMTS.Application.Common.Models;

/// <summary>
/// The orders a lot is harvested for: the orders (not cancelled) its harvest plan serves, and the trader accounts of their customers. A lot outside a plan has none. The weighing no longer reads it: the trader of a
/// weighing sheet is the customer of the sheet's order (<see cref="OMTS.Application.Features.Harvest.SheetOrderFacts"/>); this tells which orders a sheet may be made for besides the open ones.
/// </summary>
/// <param name="OrderCodes">DH000001, … oldest code first.</param>
/// <param name="Traders">The distinct trader accounts among the customers of those orders; a walk-in order or a customer without an account adds none.</param>
/// <param name="UnacceptedRequestCodes">
/// The purchase requests behind those orders that the Owner has not accepted yet (awaiting the answer, the staff, or the trader's agreement to other terms), oldest code first: the lot is not weighed
/// until they are (owner decision of 02/12/2026, HarvestLotRequestGuard). An order made without a request adds none.
/// </param>
public sealed record HarvestLotOrders(Guid LotId, IReadOnlyList<string> OrderCodes, IReadOnlyList<HarvestLotTrader> Traders, IReadOnlyList<string> UnacceptedRequestCodes)
{
    /// <summary>The trader of the lot (owner decision of 24/11/2026): the one trader account of its orders; none when there is no trader account, or more than one.</summary>
    public HarvestLotTrader? Trader => Traders.Count == 1 ? Traders[0] : null;

    public static HarvestLotOrders None(Guid lotId) => new(lotId, [], [], []);
}

/// <summary>A trader account a lot is harvested for, with the name of its customer profile.</summary>
public sealed record HarvestLotTrader(Guid AccountId, string Name);
