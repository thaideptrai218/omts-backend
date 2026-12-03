using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The weighing sheets of a lot (owner decision of 03/12/2026): a lot holds one or more sheets, each for at most one sales order. Only the Cooperative Owner makes a sheet for an order, sets, changes or removes a sheet's
/// order, and deletes an empty sheet; anyone who may weigh the lot (HarvestLots Edit on its zone) makes and uses the sheet without an order, which is free stock. An order is an open one (Draft or Delivering) or a
/// non-cancelled order of the lot's harvest plan; several sheets may be for one order. Changing or removing the order clears the agreement, closes the old trader's open reports with a note, and takes the old trader's
/// cages off the sheet when the trader is another account; a sheet that is completed is sent to the new trader at once. Nothing changes on a sheet that has an invoice (409 <see cref="HarvestSheetLoader.InvoicedReason"/>).
/// A sheet is deleted only when it is empty and was never completed; a lot keeps at least one. A lot with several product lines (an older lot) keeps its one sheet, as its lines are weighed per sheet. When an order is
/// cancelled, or taken off a harvest plan, its sheets that are not invoiced lose it (<see cref="DetachOrderAsync"/>, <see cref="PlanOrderRefusalAsync"/>). Every change is audited on the lot.
/// </summary>
public sealed class HarvestLotSheetService(
    HarvestSheetLoader loader,
    IHarvestLotRepository lots,
    LotWeighingSheetBuilder sheetViews,
    HarvestWeighingNotifier notifier,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string OrderField = "Sales order";
    public const string NotOwnerReason = "OWNER_ONLY";
    public const string SheetHasWeighingReason = "SHEET_HAS_WEIGHING";
    public const string LastSheetReason = "LAST_SHEET";
    public const string SeveralLinesReason = "LOT_HAS_SEVERAL_LINES";
    public const string PlanOrderInvoicedReason = "PLAN_ORDER_INVOICED";

    /// <summary>The automatic note that closes a report of the old trader when the order of the sheet changes.</summary>
    private const string ClosedNote = "Đơn của phiếu cân đã đổi nên báo cáo này được đóng tự động.";

    private const int MaxNumberAttempts = 3;

    /// <summary>The lot's counts and its sheets, one row each, by number. Harvests View.</summary>
    public async Task<Result<LotWeighingSummary>> ListAsync(Guid lotId, CancellationToken cancellationToken)
    {
        var lot = await loader.ViewableLotAsync(lotId, cancellationToken);
        return lot.IsSuccess ? await sheetViews.SummaryAsync(lot.Value!, await loader.CallerAsync(lot.Value!, cancellationToken), cancellationToken) : lot.Error!;
    }

    /// <summary>
    /// Makes a sheet of the lot. Without an order: anyone who may weigh the lot, and the lot's sheet without an order that is not invoiced is returned when there is one. With an order: the Owner only (403 otherwise);
    /// 400 MSG-GEN-01 on <see cref="OrderField"/> when it is not an order the sheet may be for; 409 when the lot has several product lines.
    /// </summary>
    public async Task<Result<WeighingSheetView>> CreateAsync(Guid lotId, CreateWeighingSheetRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Forgets the rows of a lost attempt, so the next one reads the sheets made meanwhile.
            unitOfWork.DiscardChanges();
            var found = await loader.EditableLotAsync(lotId, cancellationToken);
            if (!found.IsSuccess)
            {
                return found.Error!;
            }

            var lot = found.Value!;
            var caller = await loader.CallerAsync(lot, cancellationToken);
            SalesOrder? order = null;
            if (request.SalesOrderId is { } orderId)
            {
                if (!caller.IsOwner)
                {
                    return OwnerOnly();
                }

                var read = await OrderForSheetAsync(lot, orderId, cancellationToken);
                if (!read.IsSuccess)
                {
                    return read.Error!;
                }

                order = read.Value;
            }
            else
            {
                var invoiced = await lots.InvoicedSheetIdsAsync([.. lot.Sheets.Select(s => s.Id)], cancellationToken);
                if (lot.Sheets.OrderBy(s => s.Number).FirstOrDefault(s => s.SalesOrderId is null && !invoiced.Contains(s.Id)) is { } existing)
                {
                    return await sheetViews.BuildAsync(lot, existing, caller, traderView: false, cancellationToken);
                }
            }

            if (lot.ProductLines.Count > 1 && lot.Sheets.Count > 0)
            {
                return SeveralLines(lot);
            }

            if (lot.Sheets.Count > 0 && lot.Sheets.Max(s => s.Number) >= HarvestLotWeighingSheet.MaxNumber)
            {
                return AppError.Conflict(UserMessages.HarvestRefused($"Lô {lot.LotCode} đã có quá nhiều phiếu cân."));
            }

            var sheet = LotSheetFactory.Next(lot, order);
            lots.AddSheet(sheet);
            audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.SheetCreated, lot, lot.Raft.ZoneId) with { After = new { Sheet = sheet.Code, OrderCode = order?.Code } });
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (DuplicateRecordException) when (attempt < MaxNumberAttempts)
            {
                continue;
            }
            catch (DuplicateRecordException exception)
            {
                throw new ConcurrencyConflictException(exception);
            }

            return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
        }
    }

    /// <summary>
    /// Sets, changes or removes the order of the sheet: the Owner only (403 otherwise), the sheet not invoiced (409), MSG06 when the sheet changed since it was read. The agreement is cleared, the old trader's open
    /// reports are closed with a note, and the old trader's cages go when the trader is another account; a completed sheet is sent to the new trader. The same order again changes nothing.
    /// </summary>
    public async Task<Result<WeighingSheetView>> ChangeOrderAsync(Guid lotId, Guid sheetId, ChangeWeighingSheetOrderRequest request, CancellationToken cancellationToken)
    {
        var editable = await loader.ForEditAsync(lotId, sheetId, weighing: false, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var (lot, sheet) = (editable.Value!.Lot, editable.Value.Sheet);
        var caller = await loader.CallerAsync(lot, cancellationToken);
        if (!caller.IsOwner)
        {
            return OwnerOnly();
        }

        if (await rowVersions.CheckAsync(sheet, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        SalesOrder? order = null;
        if (request.SalesOrderId is { } orderId)
        {
            if (orderId == sheet.SalesOrderId)
            {
                return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
            }

            var read = await OrderForSheetAsync(lot, orderId, cancellationToken);
            if (!read.IsSuccess)
            {
                return read.Error!;
            }

            order = read.Value;
        }
        else if (sheet.SalesOrderId is null)
        {
            return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
        }

        var before = new { Sheet = sheet.Code, OrderCode = sheet.SalesOrder?.Code };
        var oldTrader = SheetOrderFacts.TraderAccountOf(sheet);
        sheet.SalesOrderId = order?.Id;
        sheet.SalesOrder = order;
        ReleaseTrader(lot, sheet, oldTrader);
        unitOfWork.MarkChanged(sheet);
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.SheetOrderChanged, lot, lot.Raft.ZoneId) with
        {
            Before = before, After = new { Sheet = sheet.Code, OrderCode = order?.Code },
        });
        if (SheetOrderFacts.TraderAccountOf(sheet) is { } newTrader && sheet.WeighedKg is not null && !LotWeighingSheetBuilder.NeedsCompleting(lot, sheet))
        {
            await notifier.SentAsync(lot, sheet, newTrader, [], cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await sheetViews.BuildAsync(lot, sheet, caller, traderView: false, cancellationToken);
    }

    /// <summary>
    /// Deletes a sheet: the Owner only (403 otherwise), the sheet not invoiced, with no cage on either side, never completed and with no report, and the lot keeps at least one sheet (409 otherwise).
    /// </summary>
    public async Task<Result<LotWeighingSummary>> DeleteAsync(Guid lotId, Guid sheetId, CancellationToken cancellationToken)
    {
        var editable = await loader.ForEditAsync(lotId, sheetId, weighing: false, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var (lot, sheet) = (editable.Value!.Lot, editable.Value.Sheet);
        var caller = await loader.CallerAsync(lot, cancellationToken);
        if (!caller.IsOwner)
        {
            return OwnerOnly();
        }

        if (lot.Sheets.Count <= 1)
        {
            return Refused($"Lô {lot.LotCode} phải còn ít nhất một phiếu cân.", LastSheetReason, sheet);
        }

        if (sheet.Cages.Count > 0 || sheet.TraderCages.Count > 0 || sheet.WeighedKg is not null || sheet.CageDisputes.Count > 0)
        {
            return Refused($"Phiếu cân {sheet.Code} đã có lồng hoặc số cân nên không xóa được.", SheetHasWeighingReason, sheet);
        }

        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.SheetDeleted, lot, lot.Raft.ZoneId) with { Before = new { Sheet = sheet.Code, OrderCode = sheet.SalesOrder?.Code } });
        lot.Sheets.Remove(sheet);
        lots.RemoveSheet(sheet);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await sheetViews.SummaryAsync(lot, caller, cancellationToken);
    }

    /// <summary>
    /// An order was cancelled: its sheets that are not invoiced lose it and become free stock. The caller saves, so the change and the cancellation are one. The reports of the trader are closed and the trader's cages
    /// taken off, as for a change of order.
    /// </summary>
    public async Task DetachOrderAsync(Guid orderId, string reason, CancellationToken cancellationToken) =>
        await DetachAsync(await lots.SheetsOfOrderForEditAsync(orderId, null, cancellationToken), reason, cancellationToken);

    /// <summary>
    /// 409 <see cref="PlanOrderInvoicedReason"/> when one of the orders taken off a harvest plan has an invoiced sheet on a lot of that plan: an order cannot leave a plan while it is invoiced there. Null otherwise.
    /// </summary>
    public async Task<AppError?> PlanOrderRefusalAsync(Guid planId, IReadOnlyCollection<Guid> removedOrderIds, CancellationToken cancellationToken)
    {
        foreach (var orderId in removedOrderIds)
        {
            var sheets = await lots.SheetsOfOrderForEditAsync(orderId, planId, cancellationToken);
            var invoiced = await lots.InvoicedSheetIdsAsync([.. sheets.Select(s => s.Id)], cancellationToken);
            if (sheets.FirstOrDefault(s => invoiced.Contains(s.Id)) is { } sheet)
            {
                return new AppError(
                    ErrorKind.Conflict,
                    UserMessages.HarvestRefused($"Đơn {sheet.SalesOrder?.Code} đã có hóa đơn ở phiếu cân {sheet.Code} nên không gỡ được khỏi kế hoạch."),
                    new Dictionary<string, object?> { ["reasonCode"] = PlanOrderInvoicedReason, ["sheetCode"] = sheet.Code, ["orderCode"] = sheet.SalesOrder?.Code, ["field"] = "SalesOrderIds" });
            }
        }

        return null;
    }

    /// <summary>Orders were taken off a harvest plan: their sheets that are not invoiced on the lots of that plan lose them. Check <see cref="PlanOrderRefusalAsync"/> first; the caller saves.</summary>
    public async Task DetachPlanOrdersAsync(Guid planId, IReadOnlyCollection<Guid> removedOrderIds, string planCode, CancellationToken cancellationToken)
    {
        foreach (var orderId in removedOrderIds)
        {
            await DetachAsync(await lots.SheetsOfOrderForEditAsync(orderId, planId, cancellationToken), $"Đơn đã được gỡ khỏi kế hoạch {planCode}.", cancellationToken);
        }
    }

    private async Task DetachAsync(IReadOnlyList<HarvestLotWeighingSheet> sheets, string reason, CancellationToken cancellationToken)
    {
        var invoiced = await lots.InvoicedSheetIdsAsync([.. sheets.Select(s => s.Id)], cancellationToken);
        foreach (var sheet in sheets.Where(s => !invoiced.Contains(s.Id)))
        {
            var lot = sheet.Lot;
            var before = new { Sheet = sheet.Code, OrderCode = sheet.SalesOrder?.Code };
            ReleaseTrader(lot, sheet, SheetOrderFacts.TraderAccountOf(sheet));
            sheet.SalesOrderId = null;
            sheet.SalesOrder = null;
            unitOfWork.MarkChanged(sheet);
            audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.SheetOrderDetached, lot, lot.Raft.ZoneId) with { Before = before, After = new { Sheet = sheet.Code, OrderCode = (string?)null }, Reason = reason });
        }
    }

    /// <summary>
    /// The sheet's trader changes (or goes): the agreement is cleared, the old trader's open reports are closed with a note, and their cages go when the sheet's trader is another account. Call after the order is
    /// set to its new value; <paramref name="oldTrader"/> is the trader before.
    /// </summary>
    internal void ReleaseTrader(HarvestLot lot, HarvestLotWeighingSheet sheet, Guid? oldTrader)
    {
        ClearAgreement(sheet);
        AnswerOpenReports(sheet, ClosedNote);

        if (oldTrader is not null && oldTrader != SheetOrderFacts.TraderAccountOf(sheet))
        {
            foreach (var cage in sheet.TraderCages.ToList())
            {
                sheet.TraderCages.Remove(cage);
                lots.RemoveTraderCage(cage);
            }
        }
    }

    /// <summary>The reports of the trader that wait are closed with <paramref name="note"/>, at the cooperative's kg as they are.</summary>
    internal void AnswerOpenReports(HarvestLotWeighingSheet sheet, string note)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var dispute in LotWeighingRounds.Open(sheet))
        {
            var kg = sheet.Cages.FirstOrDefault(c => c.Number == dispute.CageNumber)?.Kg ?? 0m;
            dispute.Answer = kg != dispute.CooperativeKg ? CageDisputeAnswer.Reweighed : CageDisputeAnswer.Kept;
            dispute.AnswerKg = kg;
            dispute.AnswerNote = note;
            dispute.AnsweredAt = now;
            dispute.AnsweredByAccountId = currentUser.AccountId;
        }
    }

    /// <summary>The agreement of the sheet, and its closing if it has one, are cleared: the trader of its order agrees again, once the weighing is sent.</summary>
    internal static void ClearAgreement(HarvestLotWeighingSheet sheet)
    {
        sheet.WeighingClosedAt = null;
        sheet.WeighingClosedByAccountId = null;
        sheet.WeighingCloseReason = null;
        sheet.WeighingAgreedAt = null;
        sheet.WeighingAgreedByAccountId = null;
        sheet.WeighingAgreedKg = null;
        sheet.WeighingAgreedFor = null;
    }

    /// <summary>The order a sheet may be for: not cancelled, and open (Draft or Delivering) or an order of the lot's harvest plan; else MSG-GEN-01 on <see cref="OrderField"/>.</summary>
    private async Task<Result<SalesOrder>> OrderForSheetAsync(HarvestLot lot, Guid orderId, CancellationToken cancellationToken)
    {
        var order = await lots.FindOrderForSheetAsync(orderId, cancellationToken);
        if (order is null || order.StatusId == StatusIds.SalesOrder.Cancelled)
        {
            return AppError.Invalid(OrderField);
        }

        var open = order.StatusId is StatusIds.SalesOrder.Draft or StatusIds.SalesOrder.Delivering;
        return open || (await lots.OrdersOfAsync([lot.Id], cancellationToken))[lot.Id].OrderCodes.Contains(order.Code) ? order : AppError.Invalid(OrderField);
    }

    internal static AppError OwnerOnly() => new(
        ErrorKind.Forbidden, UserMessages.NoPermission, new Dictionary<string, object?> { ["reasonCode"] = NotOwnerReason });

    private static AppError SeveralLines(HarvestLot lot) => new(
        ErrorKind.Conflict,
        UserMessages.HarvestRefused($"Lô {lot.LotCode} chia thành nhiều sản phẩm nên chỉ có một phiếu cân."),
        new Dictionary<string, object?> { ["reasonCode"] = SeveralLinesReason, ["lotCode"] = lot.LotCode });

    private static AppError Refused(string text, string reason, HarvestLotWeighingSheet sheet) => new(
        ErrorKind.Conflict, UserMessages.HarvestRefused(text), new Dictionary<string, object?> { ["reasonCode"] = reason, ["sheetCode"] = sheet.Code });
}
