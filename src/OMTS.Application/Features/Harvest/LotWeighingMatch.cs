using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The two weighings of a lot with a trader (decision of 03/12/2026): there is one scale at the port, so both sides must record the same kg for the same cage numbers before the trader agrees and the Owner closes
/// the weighing. Until the trader has recorded every cage the cooperative weighed, the trader is not shown the cooperative's kg. The lot must be read with the cages of both sides.
/// </summary>
public static class LotWeighingMatch
{
    public const string NotMatchingReason = "CAGES_NOT_MATCHING";
    public const string TraderNotFinishedReason = "TRADER_NOT_FINISHED";
    public const string LockedReason = "WEIGHING_LOCKED";

    /// <summary>The numbers of the cages one side has and the other does not, or has with another kg.</summary>
    public static IReadOnlyList<int> Mismatched(HarvestLot lot)
    {
        var mine = lot.Cages.ToDictionary(c => c.Number, c => c.Kg);
        var theirs = lot.TraderCages.ToDictionary(c => c.Number, c => c.Kg);
        return [.. mine.Keys.Union(theirs.Keys).Where(n => !mine.TryGetValue(n, out var a) || !theirs.TryGetValue(n, out var b) || a != b).Order()];
    }

    /// <summary>The trader recorded a kg for every cage the cooperative weighed.</summary>
    public static bool TraderFinished(HarvestLot lot) => !lot.Cages.Select(c => c.Number).Except(lot.TraderCages.Select(c => c.Number)).Any();

    /// <summary>The cooperative's kg are kept from the trader: the trader has not finished and the weighing is not closed.</summary>
    public static bool HidesCooperativeKg(HarvestLot lot) => !lot.IsWeighingClosed && !TraderFinished(lot);

    /// <summary>A cage of either side was weighed, corrected or removed: an agreement given before no longer holds.</summary>
    public static void WithdrawAgreement(HarvestLot lot)
    {
        lot.WeighingAgreedAt = null;
        lot.WeighingAgreedByAccountId = null;
        lot.WeighingAgreedKg = null;
        lot.WeighingAgreedFor = null;
    }

    public static AppError NotMatching(HarvestLot lot, IReadOnlyList<int> numbers) => Refused(
        $"Lô {lot.LotCode} còn {numbers.Count} lồng chưa khớp giữa hai bên (lồng {string.Join(", ", numbers.Take(10))}{(numbers.Count > 10 ? "…" : "")}). Hai bên sửa cho khớp rồi mới chốt.",
        NotMatchingReason, lot, ("cageNumbers", numbers));

    /// <summary>409 while the weighing is closed; null while it is open.</summary>
    public static AppError? Locked(HarvestLot lot) =>
        lot.IsWeighingClosed ? Refused($"Phiếu cân lô {lot.LotCode} đã chốt. Chủ HTX mở lại phiếu cân rồi mới sửa được.", LockedReason, lot) : null;

    public static AppError Refused(string text, string reason, HarvestLot lot, params (string Key, object? Value)[] more)
    {
        var data = new Dictionary<string, object?> { ["reasonCode"] = reason, ["lotCode"] = lot.LotCode };
        foreach (var (key, value) in more)
        {
            data[key] = value;
        }

        return new AppError(ErrorKind.Conflict, UserMessages.HarvestRefused(text), data);
    }

    /// <summary>
    /// Runs a change of a lot's weighing alone: changes of one lot (cages of both sides, completing, agreeing, closing) wait for each other, so none decides on cages another is changing. The row version of the lot
    /// does not move on a cage, so it cannot do this.
    /// </summary>
    public static Task<Result<T>> AloneAsync<T>(IUnitOfWork unitOfWork, Guid lotId, Func<Task<Result<T>>> work, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async () =>
            {
                await unitOfWork.LockAsync($"lot-weighing:{lotId:N}", cancellationToken);
                return await work();
            },
            result => result.IsSuccess,
            cancellationToken);
}
