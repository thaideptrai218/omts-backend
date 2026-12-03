namespace OMTS.Application.Features.Harvest;

/// <summary>Makes a weighing sheet of the lot.</summary>
/// <param name="SalesOrderId">
/// The order the sheet is for: an open order (Draft or Delivering) or a non-cancelled order of the lot's harvest plan; only the Cooperative Owner makes a sheet with an order. Left out, the sheet is for no order yet: anyone
/// who may weigh the lot makes it, and the lot's sheet without an order that is not invoiced is returned when it exists.
/// </param>
public sealed record CreateWeighingSheetRequest(Guid? SalesOrderId);

/// <summary>Sets, changes or removes the order of a sheet (the Cooperative Owner only).</summary>
/// <param name="SalesOrderId">The new order, as for a new sheet; null removes the order, so the sheet is free stock.</param>
/// <param name="RowVersion">The version of the sheet it was read at (NFR-09).</param>
public sealed record ChangeWeighingSheetOrderRequest(Guid? SalesOrderId, string? RowVersion);
