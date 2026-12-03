using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The two weighings of a sheet with a trader (owner decision of 03/12/2026): there is one scale at the port, so both sides must record the same kg for the same cage numbers before the trader agrees and the Owner
/// closes the sheet. Until the trader has recorded every cage the cooperative weighed, the trader is not shown the cooperative's kg. The sheet must be read with its order, the customer and the cages of both sides.
/// </summary>
public static class SheetWeighingMatch
{
    public const string NotMatchingReason = "CAGES_NOT_MATCHING";
    public const string TraderNotFinishedReason = "TRADER_NOT_FINISHED";
    public const string LockedReason = "WEIGHING_LOCKED";

    /// <summary>The numbers of the cages one side has and the other does not, or has with another kg.</summary>
    public static IReadOnlyList<int> Mismatched(HarvestLotWeighingSheet sheet)
    {
        var mine = sheet.Cages.ToDictionary(c => c.Number, c => c.Kg);
        var theirs = sheet.TraderCages.ToDictionary(c => c.Number, c => c.Kg);
        return [.. mine.Keys.Union(theirs.Keys).Where(n => !mine.TryGetValue(n, out var a) || !theirs.TryGetValue(n, out var b) || a != b).Order()];
    }

    /// <summary>The cages the cooperative weighed that the trader has no kg for: all a trader who has not finished may be told, as a difference of kg would give the cooperative's away.</summary>
    public static IReadOnlyList<int> NotEntered(HarvestLotWeighingSheet sheet) => [.. sheet.Cages.Select(c => c.Number).Except(sheet.TraderCages.Select(c => c.Number)).Order()];

    public static bool TraderFinished(HarvestLotWeighingSheet sheet) => NotEntered(sheet).Count == 0;

    /// <summary>The cooperative's kg are kept from the trader: the sheet has a trader who has not finished, and it is not closed.</summary>
    public static bool HidesCooperativeKg(HarvestLotWeighingSheet sheet) => SheetOrderFacts.TraderAccountOf(sheet) is not null && !sheet.IsWeighingClosed && !TraderFinished(sheet);

    public static AppError NotMatching(HarvestLotWeighingSheet sheet, IReadOnlyList<int> numbers) => Refused(
        $"Phiếu cân {sheet.Code} còn {numbers.Count} lồng chưa khớp giữa hai bên (lồng {string.Join(", ", numbers.Take(10))}{(numbers.Count > 10 ? "…" : "")}). Hai bên sửa cho khớp.",
        NotMatchingReason, sheet, ("cageNumbers", numbers));

    public static AppError NotFinished(HarvestLotWeighingSheet sheet) => Refused($"Bạn chưa nhập đủ các lồng HTX đã cân ở phiếu {sheet.Code}.", TraderNotFinishedReason, sheet);

    /// <summary>409 while the sheet is closed; null while it is open.</summary>
    public static AppError? Locked(HarvestLotWeighingSheet sheet) =>
        sheet.IsWeighingClosed ? Refused($"Phiếu cân {sheet.Code} đã chốt. Chủ HTX mở lại phiếu cân rồi mới sửa được.", LockedReason, sheet) : null;

    public static AppError Refused(string text, string reason, HarvestLotWeighingSheet sheet, params (string Key, object? Value)[] more)
    {
        var data = new Dictionary<string, object?> { ["reasonCode"] = reason, ["sheetCode"] = sheet.Code };
        foreach (var (key, value) in more)
        {
            data[key] = value;
        }

        return new AppError(ErrorKind.Conflict, UserMessages.HarvestRefused(text), data);
    }

    /// <summary>
    /// Runs a change of a lot's weighing alone: cages of both sides, completing, agreeing, reporting and closing wait for each other, so none decides on cages another is changing (a cage does not move the version of its
    /// sheet). The lock is the lot's, as completing a sheet works out the figures of the whole lot.
    /// </summary>
    public static Task<Result<T>> AloneAsync<T>(IUnitOfWork unitOfWork, Guid lotId, Func<Task<Result<T>>> work, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(
            async () =>
            {
                await unitOfWork.LockAsync($"lot-weighing:{lotId:N}", cancellationToken);
                // A retried transaction reads again what the failed one had changed.
                unitOfWork.DiscardChanges();
                return await work();
            },
            result => result.IsSuccess,
            cancellationToken);
}
