using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Models;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// What keeps a lot off an invoice besides its status and its kg (decisions of 02/12/2026): a lot harvested for an order that is still open is sold to that order only, and a lot whose cages were corrected since its
/// weighing was completed waits for the weighing to be completed again, as the kg of the lot are still the old ones. Once the order is Completed or Cancelled, what is left of the lot may be sold to any order.
/// </summary>
public sealed class HarvestLotInvoiceGuard(IHarvestLotRepository lots)
{
    public const string ForAnotherOrderReason = "LOT_FOR_ANOTHER_ORDER";
    public const string NotCompletedReason = "WEIGHING_NOT_COMPLETED";

    /// <summary>The first refusal of the lots for this order (none: an invoice made without one), null when every lot may be invoiced.</summary>
    public async Task<AppError?> EnsureInvoiceableAsync(IEnumerable<HarvestLot> chosen, Guid? orderId, CancellationToken cancellationToken)
    {
        var distinct = chosen.DistinctBy(l => l.Id).ToList();
        if (distinct.Count == 0)
        {
            return null;
        }

        var ids = distinct.Select(l => l.Id).ToList();
        return ReservedFor(distinct, await lots.OpenOrdersOfAsync(ids, cancellationToken), orderId)
            ?? NotCompleted(distinct, await lots.CagesOfAsync(ids, cancellationToken));
    }

    /// <summary>The open orders that hold a lot back from <paramref name="orderId"/>: none when the lot has no open order, or when it is harvested for this one.</summary>
    public static IReadOnlyList<LotOpenOrder> HoldingBack(IEnumerable<LotOpenOrder> openOrdersOfLot, Guid? orderId)
    {
        var open = openOrdersOfLot.ToList();
        return open.Any(o => o.OrderId == orderId) ? [] : open;
    }

    private static AppError? ReservedFor(IReadOnlyList<HarvestLot> chosen, IReadOnlyList<LotOpenOrder> openOrders, Guid? orderId)
    {
        foreach (var lot in chosen)
        {
            if (HoldingBack(openOrders.Where(o => o.LotId == lot.Id), orderId).MinBy(o => o.OrderCode, StringComparer.Ordinal) is { } held)
            {
                return new AppError(
                    ErrorKind.Conflict,
                    UserMessages.HarvestRefused($"Lô {lot.LotCode} được thu cho đơn {held.OrderCode} chưa hoàn tất nên chưa bán cho đơn khác được."),
                    new Dictionary<string, object?> { ["reasonCode"] = ForAnotherOrderReason, ["lotCode"] = lot.LotCode, ["orderCode"] = held.OrderCode });
            }
        }

        return null;
    }

    private static AppError? NotCompleted(IReadOnlyList<HarvestLot> chosen, IReadOnlyList<HarvestLotCage> cages)
    {
        // A lot never weighed is told as such by the invoice (MSG-HARVEST-07).
        var lot = chosen.FirstOrDefault(l => l.WeighedKg is not null && LotWeighingSheetBuilder.NeedsCompleting(l, [.. cages.Where(c => c.LotId == l.Id)]));
        return lot is null
            ? null
            : new AppError(
                ErrorKind.Conflict,
                UserMessages.HarvestRefused($"Lô {lot.LotCode} có lồng đã sửa sau lần cân gần nhất. Hãy hoàn tất phiếu cân lại trước khi lập hóa đơn."),
                new Dictionary<string, object?> { ["reasonCode"] = NotCompletedReason, ["lotCode"] = lot.LotCode });
    }
}
