using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Farming;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// "Chốt phiếu cân" and "Mở lại phiếu cân" of a lot with a trader (decision of 03/12/2026), by the Cooperative Owner only. The Owner closes after the trader agreed and every cage matches; for a trader who cannot
/// weigh or agree, the Owner closes on their behalf with a reason, which the trader is told. A closed weighing is locked on both sides and only then is the lot invoiced; reopening it, with a reason, withdraws the
/// agreement and is refused once the lot is on an invoice.
/// </summary>
public sealed class HarvestLotWeighingClosingService(
    IHarvestLotRepository lots,
    IHarvestLotSalesQuery sales,
    LotWeighingSheetBuilder sheets,
    HarvestWeighingNotifier notifier,
    ZoneAccessGuard zoneAccess,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IStatusCatalog statusCatalog,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string ReasonField = "Reason";
    public const string NoTraderReason = "NO_TRADER";
    public const string NotCompletedReason = "WEIGHING_NOT_COMPLETED";
    public const string NotAgreedReason = "WEIGHING_NOT_AGREED";
    public const string NotClosedReason = "WEIGHING_NOT_CLOSED";
    public const string OnInvoiceReason = "LOT_ON_INVOICE";

    public Task<Result<LotWeighingSheet>> CloseAsync(Guid lotId, CloseLotWeighingRequest request, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => CloseCoreAsync(lotId, request, cancellationToken), cancellationToken);

    public Task<Result<LotWeighingSheet>> ReopenAsync(Guid lotId, ReopenLotWeighingRequest request, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => ReopenCoreAsync(lotId, request, cancellationToken), cancellationToken);

    private async Task<Result<LotWeighingSheet>> CloseCoreAsync(Guid lotId, CloseLotWeighingRequest request, CancellationToken cancellationToken)
    {
        var found = await FindAsync(lotId, cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var (lot, traderId) = found.Value!;
        // A retry after a lost answer finds the weighing closed.
        if (lot.IsWeighingClosed)
        {
            return await SheetOfAsync(lot, cancellationToken);
        }

        var reason = LotWeighingRounds.Clean(request.Reason);
        if (request.OnBehalf && (reason is null || reason.Length > LotWeighingRounds.MaxNoteLength))
        {
            return AppError.Invalid(ReasonField);
        }

        if (await rowVersions.CheckAsync(lot, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (lot.WeighedKg is not { } weighedKg || LotWeighingSheetBuilder.NeedsCompleting(lot, [.. lot.Cages]))
        {
            return LotWeighingMatch.Refused($"Hãy hoàn tất phiếu cân lô {lot.LotCode} trước khi chốt.", NotCompletedReason, lot);
        }

        if (!request.OnBehalf)
        {
            if (LotWeighingMatch.Mismatched(lot) is { Count: > 0 } mismatched)
            {
                return LotWeighingMatch.NotMatching(lot, mismatched);
            }

            if (!lot.IsWeighingAgreed)
            {
                return LotWeighingMatch.Refused($"Thương lái chưa đồng ý số cân lô {lot.LotCode} nên chưa chốt được.", NotAgreedReason, lot);
            }
        }

        lot.WeighingClosedAt = timeProvider.GetUtcNow();
        lot.WeighingClosedByAccountId = currentUser.AccountId;
        lot.WeighingCloseReason = request.OnBehalf ? reason : null;
        audit.Record(HarvestLotAudit.Entry(request.OnBehalf ? HarvestLotAudit.WeighingClosedOnBehalf : HarvestLotAudit.WeighingClosed, lot, lot.Raft.ZoneId) with
        {
            Reason = lot.WeighingCloseReason,
            // Both weighings as they were closed.
            After = new
            {
                WeighedKg = weighedKg,
                Cages = lot.Cages.OrderBy(c => c.Number).Select(c => new { c.Number, c.Kg }).ToList(),
                TraderCages = lot.TraderCages.OrderBy(c => c.Number).Select(c => new { c.Number, c.Kg }).ToList(),
            },
        });
        unitOfWork.MarkChanged(lot);
        await notifier.ClosedAsync(lot, traderId, weighedKg, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    private async Task<Result<LotWeighingSheet>> ReopenCoreAsync(Guid lotId, ReopenLotWeighingRequest request, CancellationToken cancellationToken)
    {
        var found = await FindAsync(lotId, cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var (lot, traderId) = found.Value!;
        if (!lot.IsWeighingClosed)
        {
            return LotWeighingMatch.Refused($"Phiếu cân lô {lot.LotCode} chưa chốt.", NotClosedReason, lot);
        }

        var reason = LotWeighingRounds.Clean(request.Reason);
        if (reason is null || reason.Length > LotWeighingRounds.MaxNoteLength)
        {
            return AppError.Invalid(ReasonField);
        }

        if (await rowVersions.CheckAsync(lot, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (await sales.IsOnAnyInvoiceAsync(lot.Id, cancellationToken))
        {
            return LotWeighingMatch.Refused($"Lô {lot.LotCode} đã lên hóa đơn nên không mở lại phiếu cân được.", OnInvoiceReason, lot);
        }

        var before = new { lot.WeighingClosedAt, lot.WeighingCloseReason };
        lot.WeighingClosedAt = null;
        lot.WeighingClosedByAccountId = null;
        lot.WeighingCloseReason = null;
        LotWeighingMatch.WithdrawAgreement(lot);
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.WeighingReopened, lot, lot.Raft.ZoneId) with { Reason = reason, Before = before });
        unitOfWork.MarkChanged(lot);
        await notifier.ReopenedAsync(lot, traderId, reason, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    /// <summary>The lot of a trader that is not Closed, for the Owner.</summary>
    private async Task<Result<(HarvestLot Lot, Guid TraderId)>> FindAsync(Guid lotId, CancellationToken cancellationToken)
    {
        unitOfWork.DiscardChanges();
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null)
        {
            return AppError.NotFound;
        }

        if (!await zoneAccess.IsCooperativeOwnerAsync(cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (lot.StatusId == StatusIds.HarvestLot.Closed)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        return (await lots.OrdersOfAsync([lot.Id], cancellationToken))[lot.Id].Trader is { } trader
            ? (lot, trader.AccountId)
            : LotWeighingMatch.Refused($"Lô {lot.LotCode} không có thương lái có tài khoản nên không cần chốt phiếu cân.", NoTraderReason, lot);
    }

    private Task<LotWeighingSheet> SheetOfAsync(HarvestLot lot, CancellationToken cancellationToken) => sheets.BuildAsync(lot, canEdit: true, traderView: false, cancellationToken);
}
