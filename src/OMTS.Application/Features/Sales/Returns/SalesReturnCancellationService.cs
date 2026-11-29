using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.Payments;
using OMTS.Application.Features.Sales.Products;
using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Application.Features.Sales.Refunds;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Returns;

/// <summary>
/// CLAIM-03.3 – the Cooperative Owner cancels a sales return recorded by mistake, with a reason (the API lets the Owner only). It then counts nowhere (BR-CLAIM-03): not in the debt or the reports,
/// its kg leave the lot figures and the product ledger (its Return rows are undone), the discarded lot is listed on the provenance page again and the invoice can be corrected or cancelled again.
/// The payment voucher of its refund is cancelled with it, so the debt is back as it was before the return, and a quality claim it carried out goes back from Resolved to Accepted. Each lot keeps its status, whatever happened to it since, so nothing is reopened or closed; a lot closed since still holds no stock, so its close is written again for the kg the reversal took off. Before the remaining kg of a lot goes below zero the Owner is warned (MSG-CLAIM-06). A cancellation sends no notification.
/// </summary>
public sealed class SalesReturnCancellationService(
    ISalesReturnRepository salesReturns,
    IHarvestLotSalesQuery lotSales,
    ProductStockLedger productLedger,
    SalesRefundVouchers refundVouchers,
    QualityClaimResolutions claimResolutions,
    SalesReturnViews views,
    ZoneAccessGuard zoneAccess,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string CancelledAction = "SalesReturn.Cancelled";

    public async Task<Result<SalesReturnView>> CancelAsync(Guid returnId, CancelSalesReturnRequest request, CancellationToken cancellationToken)
    {
        var salesReturn = await salesReturns.GetForEditAsync(returnId, cancellationToken);
        if (salesReturn is null)
        {
            return AppError.NotFound;
        }

        var refusal = SalesInvoiceAllowedActions.CancelReturnRefusal(salesReturn.IsStanding, await zoneAccess.IsCooperativeOwnerAsync(cancellationToken));
        if (refusal == SalesReturnRefusal.NotPermitted)
        {
            return AppError.Forbidden;
        }

        if (refusal == SalesReturnRefusal.NoSalesReturn)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"{SalesReturnRules.ObjectName} {salesReturn.Code}", statusCatalog.DisplayNameOf(salesReturn.StatusId)));
        }

        if (await rowVersions.CheckAsync(salesReturn, request.RowVersion, cancellationToken) is { } stale)
        {
            return stale;
        }

        if (CustomerPaymentRules.Reason(request.Reason) is not { } reason)
        {
            return AppError.Invalid("Reason");
        }

        if (!request.ConfirmNegativeRemaining && await NegativeRemainingAsync(salesReturn, cancellationToken) is { } warning)
        {
            return warning;
        }

        var lots = salesReturn.Lines.Select(l => l.HarvestLot).DistinctBy(l => l.Id).ToList();
        lots.ForEach(unitOfWork.MarkChanged);
        var invoice = salesReturn.Invoice;
        unitOfWork.MarkChanged(invoice);
        if (invoice.Customer is { } customer)
        {
            unitOfWork.MarkChanged(customer);
        }

        // The oysters that went back for sale leave the product ledger again.
        await productLedger.ReverseReturnAsync(salesReturn, cancellationToken);
        salesReturn.StatusId = StatusIds.SalesReturn.Cancelled;
        salesReturn.CancelledAt = timeProvider.GetUtcNow();
        salesReturn.CancelledByAccountId = currentUser.AccountId;
        salesReturn.CancelReason = reason;
        var voucher = await refundVouchers.CancelOfReturnAsync(salesReturn.Id, reason, cancellationToken);
        if (salesReturn.QualityClaimId is { } claimId)
        {
            await claimResolutions.ReopenAsync(claimId, nameof(SalesReturn), salesReturn.Code, reason, cancellationToken);
        }

        audit.Record(new AuditEntry(CancelledAction, SalesReturnRules.RecordType)
        {
            RecordId = salesReturn.Id,
            RecordCode = salesReturn.Code,
            ZoneId = invoice.ZoneId,
            Reason = reason,
            Before = new { Status = statusCatalog.CodeOf(StatusIds.SalesReturn.Recorded) },
            After = new { Status = statusCatalog.CodeOf(salesReturn.StatusId), salesReturn.InvoiceId, salesReturn.Value, salesReturn.DebtPart, salesReturn.RefundPart, CancelledVoucherCode = voucher?.Code },
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var view = await views.ViewAsync(salesReturn.Id, cancellationToken);
        var saved = UserMessages.Saved(SalesReturnRules.ObjectName);
        return view with { Message = saved.Text, MessageCode = saved.Code };
    }

    // MSG-CLAIM-06: only a lot whose oysters this return put back loses kg by the cancellation (BR-CLAIM-03); the discarded kg is not taken back in.
    private async Task<AppError?> NegativeRemainingAsync(SalesReturn salesReturn, CancellationToken cancellationToken)
    {
        var backForSale = salesReturn.Lines.Where(l => l.Outcome == SalesReturnOutcome.BackForSale).GroupBy(l => l.HarvestLotId).Select(g => (Lot: g.First().HarvestLot, Kg: g.Sum(l => l.ReturnedKg))).ToList();
        if (backForSale.Count == 0)
        {
            return null;
        }

        var figures = await lotSales.FiguresAsync(backForSale.Select(l => l.Lot.Id).ToList(), cancellationToken);
        var negative = backForSale
            .Select(l => (l.Lot.LotCode, Remaining: SalesReturnViews.RemainingAfterCancel(l.Lot, figures.GetValueOrDefault(l.Lot.Id, LotSalesFigures.None), l.Kg)))
            .Where(l => l.Remaining < 0m)
            .OrderBy(l => l.LotCode, StringComparer.Ordinal)
            .ToList();
        if (negative.Count == 0)
        {
            return null;
        }

        var lotText = string.Join(", ", negative.Select(l => $"{l.LotCode} ({l.Remaining.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} kg)"));
        return AppError.Conflict(
            UserMessages.SalesReturnNegativeRemaining(salesReturn.Code, lotText),
            new Dictionary<string, object?> { ["confirmationField"] = "confirmNegativeRemaining", ["lots"] = negative.Select(l => new { lotCode = l.LotCode, remainingKg = l.Remaining }).ToList() });
    }
}
