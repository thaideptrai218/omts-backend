using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// Owner decision of 02/12/2026: the harvest of a purchase request is planned, staffed and locked, then the Owner accepts the request ("Nhận đơn"), and only then is it weighed. A lot of a harvest plan
/// that serves the order of a request not accepted yet (awaiting the answer, the staff, or the trader's agreement to other terms) is neither weighed cage by cage nor completed. A lot outside a plan,
/// or of orders made without a request, is weighed as before.
/// </summary>
public sealed class HarvestLotRequestGuard(IHarvestLotRepository lots)
{
    public const string ReasonCode = "REQUEST_NOT_ACCEPTED";

    /// <summary>409 MSG-GEN-09 naming the first request of the lot not accepted yet (reason code <see cref="ReasonCode"/>, <c>requestCode</c>, <c>lotCode</c>); null when the lot may be weighed.</summary>
    public async Task<AppError?> EnsureAcceptedAsync(HarvestLot lot, CancellationToken cancellationToken)
    {
        if (lot.HarvestPlanLineId is null)
        {
            return null;
        }

        var orders = (await lots.OrdersOfAsync([lot.Id], cancellationToken))[lot.Id];
        if (orders.UnacceptedRequestCodes.FirstOrDefault() is not { } requestCode)
        {
            return null;
        }

        return new AppError(
            ErrorKind.Conflict,
            UserMessages.HarvestRefused($"Yêu cầu mua {requestCode} chưa được nhận đơn. Chủ HTX nhận đơn trước rồi mới cân lô {lot.LotCode}."),
            new Dictionary<string, object?> { ["reasonCode"] = ReasonCode, ["requestCode"] = requestCode, ["lotCode"] = lot.LotCode });
    }
}
