using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// "Chốt phiếu cân" and "Mở lại phiếu cân" of a sheet with a trader (owner decision of 03/12/2026), by the Cooperative Owner only. The Owner closes after the trader agreed and every cage matches; for a trader who cannot
/// weigh or agree, the Owner closes on their behalf with a reason, which the trader is told, and their waiting reports are closed with it. A closed sheet is locked on both sides and only then invoiced; reopening it,
/// with a reason, withdraws the agreement. An invoiced sheet changes no more.
/// </summary>
public sealed class HarvestSheetClosingService(
    HarvestSheetLoader loader,
    HarvestLotSheetService lotSheets,
    LotWeighingSheetBuilder sheetViews,
    HarvestWeighingNotifier notifier,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string ReasonField = "Reason";
    public const string NoTraderReason = "NO_TRADER";
    public const string NotCompletedReason = "WEIGHING_NOT_COMPLETED";
    public const string NotAgreedReason = "WEIGHING_NOT_AGREED";
    public const string NotClosedReason = "WEIGHING_NOT_CLOSED";

    private const string OnBehalfNote = "Chủ HTX đã chốt hộ phiếu cân nên báo cáo này được đóng tự động.";

    public Task<Result<WeighingSheetView>> CloseAsync(Guid lotId, Guid sheetId, CloseWeighingSheetRequest request, CancellationToken cancellationToken) =>
        SheetWeighingMatch.AloneAsync(unitOfWork, lotId, () => CloseCoreAsync(lotId, sheetId, request, cancellationToken), cancellationToken);

    public Task<Result<WeighingSheetView>> ReopenAsync(Guid lotId, Guid sheetId, ReopenWeighingSheetRequest request, CancellationToken cancellationToken) =>
        SheetWeighingMatch.AloneAsync(unitOfWork, lotId, () => ReopenCoreAsync(lotId, sheetId, request, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> CloseCoreAsync(Guid lotId, Guid sheetId, CloseWeighingSheetRequest request, CancellationToken cancellationToken)
    {
        var found = await FindAsync(lotId, sheetId, cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var (loaded, caller, traderId) = found.Value!;
        var (lot, sheet) = loaded;
        // A retry after a lost answer finds the sheet closed.
        if (sheet.IsWeighingClosed)
        {
            return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
        }

        var reason = LotWeighingRounds.Clean(request.Reason);
        if (request.OnBehalf && (reason is null || reason.Length > LotWeighingRounds.MaxNoteLength))
        {
            return AppError.Invalid(ReasonField);
        }

        if (await rowVersions.CheckAsync(sheet, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (sheet.WeighedKg is not { } weighedKg || LotWeighingSheetBuilder.NeedsCompleting(lot, sheet))
        {
            return SheetWeighingMatch.Refused($"Hãy hoàn tất phiếu cân {sheet.Code} trước khi chốt.", NotCompletedReason, sheet);
        }

        if (!request.OnBehalf)
        {
            if (SheetWeighingMatch.Mismatched(sheet) is { Count: > 0 } mismatched)
            {
                return SheetWeighingMatch.NotMatching(sheet, mismatched);
            }

            if (!sheet.IsWeighingAgreed)
            {
                return SheetWeighingMatch.Refused($"Thương lái chưa đồng ý số cân phiếu {sheet.Code} nên chưa chốt được.", NotAgreedReason, sheet);
            }
        }

        sheet.WeighingClosedAt = timeProvider.GetUtcNow();
        sheet.WeighingClosedByAccountId = currentUser.AccountId;
        sheet.WeighingCloseReason = request.OnBehalf ? reason : null;
        lotSheets.AnswerOpenReports(sheet, OnBehalfNote);
        audit.Record(HarvestLotAudit.Entry(request.OnBehalf ? HarvestLotAudit.WeighingClosedOnBehalf : HarvestLotAudit.WeighingClosed, lot, lot.Raft.ZoneId) with
        {
            Reason = sheet.WeighingCloseReason,
            // Both weighings as they were closed.
            After = new
            {
                Sheet = sheet.Code,
                SheetKg = weighedKg,
                Cages = sheet.Cages.OrderBy(c => c.Number).Select(c => new { c.Number, c.Kg }).ToList(),
                TraderCages = sheet.TraderCages.OrderBy(c => c.Number).Select(c => new { c.Number, c.Kg }).ToList(),
            },
        });
        unitOfWork.MarkChanged(sheet);
        await notifier.ClosedAsync(sheet, traderId, weighedKg, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
    }

    private async Task<Result<WeighingSheetView>> ReopenCoreAsync(Guid lotId, Guid sheetId, ReopenWeighingSheetRequest request, CancellationToken cancellationToken)
    {
        var found = await FindAsync(lotId, sheetId, cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var (loaded, caller, traderId) = found.Value!;
        var (lot, sheet) = loaded;
        if (!sheet.IsWeighingClosed)
        {
            return SheetWeighingMatch.Refused($"Phiếu cân {sheet.Code} chưa chốt.", NotClosedReason, sheet);
        }

        var reason = LotWeighingRounds.Clean(request.Reason);
        if (reason is null || reason.Length > LotWeighingRounds.MaxNoteLength)
        {
            return AppError.Invalid(ReasonField);
        }

        if (await rowVersions.CheckAsync(sheet, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var before = new { Sheet = sheet.Code, sheet.WeighingClosedAt, sheet.WeighingCloseReason };
        HarvestLotSheetService.ClearAgreement(sheet);
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.WeighingReopened, lot, lot.Raft.ZoneId) with { Reason = reason, Before = before });
        unitOfWork.MarkChanged(sheet);
        await notifier.ReopenedAsync(sheet, traderId, reason, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
    }

    /// <summary>The sheet of a trader, on a lot not Closed and with no invoice, for the Owner.</summary>
    private async Task<Result<(LoadedSheet Loaded, SheetCaller Caller, Guid TraderId)>> FindAsync(Guid lotId, Guid sheetId, CancellationToken cancellationToken)
    {
        var editable = await loader.ForEditAsync(lotId, sheetId, weighing: false, cancellationToken, allowClosed: true);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var caller = await loader.CallerAsync(editable.Value!.Lot, cancellationToken);
        if (!caller.IsOwner)
        {
            return HarvestLotSheetService.OwnerOnly();
        }

        var sheet = editable.Value.Sheet;
        return SheetOrderFacts.TraderAccountOf(sheet) is { } trader
            ? (editable.Value, caller, trader)
            : SheetWeighingMatch.Refused($"Phiếu cân {sheet.Code} không có thương lái có tài khoản nên không cần chốt.", NoTraderReason, sheet);
    }
}
