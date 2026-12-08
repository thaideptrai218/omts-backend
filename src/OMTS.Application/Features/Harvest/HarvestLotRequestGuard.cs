using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// Owner decision of 02/12/2026: the harvest of a purchase request is planned, staffed and locked, then the Owner accepts the request ("Nhận đơn"), and only then is it weighed. A sheet whose order was made from a
/// request not accepted yet (awaiting the answer, the staff, or the trader's agreement to other terms) is neither weighed cage by cage nor completed. A sheet without an order, or of an order made without a request,
/// is weighed as before. The sheet must be read with its order and the purchase request.
/// </summary>
public static class HarvestLotRequestGuard
{
    public const string ReasonCode = "REQUEST_NOT_ACCEPTED";

    /// <summary>409 MSG-GEN-09 naming the request behind the sheet's order when it is not accepted yet (reason code <see cref="ReasonCode"/>, <c>requestCode</c>, <c>lotCode</c>, <c>sheetCode</c>); null when the sheet may be weighed.</summary>
    public static AppError? EnsureAccepted(HarvestLot lot, HarvestLotWeighingSheet sheet)
    {
        if (SheetOrderFacts.UnacceptedRequestCodeOf(sheet) is not { } requestCode)
        {
            return null;
        }

        return new AppError(
            ErrorKind.Conflict,
            UserMessages.HarvestRefused($"Yêu cầu mua {requestCode} chưa được nhận đơn. Chủ HTX nhận đơn trước rồi mới cân phiếu {sheet.Code}."),
            new Dictionary<string, object?> { ["reasonCode"] = ReasonCode, ["requestCode"] = requestCode, ["lotCode"] = lot.LotCode, ["sheetCode"] = sheet.Code });
    }

    /// <summary>
    /// Owner decision of 08/12/2026: a harvest plan is confirmed ("Chốt kế hoạch") only once every purchase request behind its orders is accepted. A cancelled order holds nothing back.
    /// 409 MSG-GEN-09 naming the requests (reason code <see cref="ReasonCode"/>, <c>requestCodes</c>); null when the plan may be confirmed. The orders must be read with their purchase request.
    /// </summary>
    public static AppError? EnsureAcceptedForConfirm(IEnumerable<SalesOrder> orders)
    {
        var codes = orders.Where(o => o.StatusId != StatusIds.SalesOrder.Cancelled)
            .Select(SheetOrderFacts.UnacceptedRequestCodeOf).OfType<string>().Order(StringComparer.Ordinal).ToList();
        if (codes.Count == 0)
        {
            return null;
        }

        return new AppError(
            ErrorKind.Conflict,
            UserMessages.HarvestRefused($"Chưa chốt được kế hoạch: yêu cầu mua {string.Join(", ", codes)} chưa được nhận đơn. Khi mọi bè đã đủ người (hoặc đã chốt lịch), hãy mở yêu cầu ở màn Đặt hàng, bấm Nhận đơn rồi chốt kế hoạch."),
            new Dictionary<string, object?> { ["reasonCode"] = ReasonCode, ["requestCodes"] = codes });
    }
}
