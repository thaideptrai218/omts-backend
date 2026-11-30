using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The cages counted at the harvest are the cages weighed at the port, so they are locked once the lot is recorded (owner decision of 30/11/2026): no correction, from the harvest or from
/// traceability, gives the lot another number of cages. A miscount is fixed by removing the lot and recording it again.
/// </summary>
public static class HarvestLotCageLock
{
    /// <summary>The reason of the MSG-GEN-09 that refuses another number of cages for a recorded lot.</summary>
    public const string Reason = "CAGES_LOCKED";

    /// <summary>409 MSG-GEN-09 when <paramref name="cagesSent"/> differs from the lot's cages; null when it is the same or not sent.</summary>
    public static AppError? Refusal(HarvestLot lot, decimal? cagesSent) =>
        cagesSent is { } cages && cages != lot.CageCount
            ? new AppError(
                ErrorKind.Conflict,
                UserMessages.HarvestRefused($"Số lồng của lô {lot.LotCode} đã khóa sau khi ghi thu hoạch ({lot.CageCount:0.##} lồng). Nếu đếm nhầm, hãy xóa lô rồi ghi thu hoạch lại."),
                new Dictionary<string, object?> { ["reasonCode"] = Reason, ["lotCode"] = lot.LotCode })
            : null;
}
