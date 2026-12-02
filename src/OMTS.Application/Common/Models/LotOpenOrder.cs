namespace OMTS.Application.Common.Models;

/// <summary>An order still open (Draft or Delivering) that a lot was harvested for: an order its harvest plan serves. A lot outside a plan has none.</summary>
public sealed record LotOpenOrder(Guid LotId, Guid OrderId, string OrderCode);
