using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// What a weighing sheet knows through its order (owner decision of 03/12/2026): the trader of a sheet is the account of the customer of its order, and a purchase request behind the order must be accepted before the sheet
/// is weighed. A sheet without an order, or whose customer has no account (a walk-in buyer), has no trader and needs no agreement. The sheet must be read with its order, the customer and the purchase request.
/// </summary>
public static class SheetOrderFacts
{
    /// <summary>The trader account of the sheet; null when it has none.</summary>
    public static Guid? TraderAccountOf(HarvestLotWeighingSheet sheet) => sheet.SalesOrder?.Customer?.AccountId;

    /// <summary>The name of the customer of the sheet's order who has an account; null when the sheet has no trader.</summary>
    public static string? TraderNameOf(HarvestLotWeighingSheet sheet) => TraderAccountOf(sheet) is null ? null : sheet.SalesOrder!.Customer!.Name;

    /// <summary>The code of the purchase request behind the sheet's order when the Owner has not accepted it yet (awaiting the answer, the staff, or the trader's agreement to other terms); null otherwise.</summary>
    public static string? UnacceptedRequestCodeOf(HarvestLotWeighingSheet sheet) => UnacceptedRequestCodeOf(sheet.SalesOrder);

    /// <summary>The same for an order, which must be read with its purchase request.</summary>
    public static string? UnacceptedRequestCodeOf(SalesOrder? order) =>
        order?.PurchaseRequest is { StatusId: StatusIds.PurchaseRequest.AwaitingResponse or StatusIds.PurchaseRequest.AwaitingStaff or StatusIds.PurchaseRequest.AwaitingTraderAgreement } request
            ? request.Code
            : null;

    /// <summary>The kg an order asks for: the quantity of its lines times the kg of their unit, over the lines of <paramref name="productIds"/> (every line when null). The order must be read with its lines.</summary>
    public static decimal OrderedKg(SalesOrder order, IReadOnlySet<Guid>? productIds = null) =>
        order.Lines.Where(l => productIds is null || productIds.Contains(l.ProductId)).Sum(l => l.Quantity * l.Factor);

    /// <summary>
    /// The kg the sheet's order asks for of the products the lot holds; null for a sheet without an order. A lot recorded before products holds no product line, so every line of the order counts.
    /// The sheet must be read with its order and the order's lines, and the lot with its product lines.
    /// </summary>
    public static decimal? OrderedKgOf(HarvestLot lot, HarvestLotWeighingSheet sheet) =>
        sheet.SalesOrder is { } order ? OrderedKg(order, lot.ProductLines.Count == 0 ? null : lot.ProductLines.Select(l => l.ProductId).ToHashSet()) : null;
}
