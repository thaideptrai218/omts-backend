using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Constants;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Sales.Debts;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.Payments;
using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Application.Features.Sales.Refunds;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.PriceAdjustments;

/// <summary>
/// The price cut that carries out an accepted offer of a quality claim (the Cooperative Owner only, the API lets the Owner only). The amount the trader accepted is taken off the invoice total, so the customer debt falls by
/// it; what the debt cannot take (the customer owes less than the cut) is paid back with a payment voucher of the cash book (<see cref="SalesRefundMath"/>). The adjustment, the cut, the voucher and the claim moving to
/// Resolved are one save. Cancelling it, with a reason, takes the cut off again, cancels the voucher and brings the claim back to Accepted, so the debt is as it was. The invoice is locked while it has a sales return.
/// </summary>
public sealed class SalesPriceAdjustmentService(
    ISalesPriceAdjustmentRepository adjustments,
    ISalesInvoiceRepository invoices,
    QualityClaimResolutions claimResolutions,
    SalesInvoiceAdvanceTrimmer trimmer,
    CustomerDebtReader debts,
    SalesRefundVouchers refundVouchers,
    SalesInvoiceOwedBackNotifier owedBack,
    SalesPriceAdjustmentViews views,
    IDocumentNumberAllocator numbers,
    IInvoiceSalesReturnCheck returnsOfInvoices,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    ICurrentUser currentUser,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public const string RecordedAction = "SalesPriceAdjustment.Recorded";
    public const string CancelledAction = "SalesPriceAdjustment.Cancelled";

    /// <summary>The action of MSG-SALE-18 when a price cut leaves money owed back: "The Owner cut the price of invoice …".</summary>
    private const string PriceCutActionText = "cut the price of";

    private sealed record Target(QualityClaim Claim, SalesInvoice Invoice);

    private sealed record CutPlan(decimal Amount, SalesRefundSplit Split, AdvanceTrim Trim, decimal DebtBefore, decimal DebtAfter, decimal PriceCutTotal, decimal Total);

    /// <summary>What the cut will do: the split of the amount (the offer of the claim when <paramref name="amount"/> is left out) and the debt after it.</summary>
    public async Task<Result<SalesPriceAdjustmentPreview>> PreviewAsync(Guid claimId, decimal? amount, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(claimId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var (claim, invoice) = loaded.Value!;
        var plan = await PlanAsync(claim, invoice, amount, forWrite: false, cancellationToken);
        if (!plan.IsSuccess)
        {
            return plan.Error!;
        }

        var p = plan.Value!;
        return new SalesPriceAdjustmentPreview(
            claim.Id, claim.Code, invoice.Id, invoice.Code, invoice.Total, claim.OfferAmount, p.Amount, p.DebtBefore, p.Split.DebtPart, p.Split.RefundPart, p.DebtAfter, CustomerDebtMath.OwedBack(p.DebtAfter),
            RowVersionGuard.Encode(claim.RowVersion));
    }

    public async Task<Result<SalesPriceAdjustmentSaved>> CreateAsync(CreateSalesPriceAdjustmentRequest request, CancellationToken cancellationToken)
    {
        if (request.ClaimId is not { } claimId)
        {
            return AppError.Invalid("Claim");
        }

        var loaded = await LoadAsync(claimId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var (claim, invoice) = loaded.Value!;
        if (await rowVersions.CheckAsync(claim, request.RowVersion, cancellationToken) is { } stale)
        {
            return stale;
        }

        if (CustomerPaymentRules.Reason(request.Reason) is not { } reason)
        {
            return AppError.Invalid("Reason");
        }

        var planned = await PlanAsync(claim, invoice, request.Amount, forWrite: true, cancellationToken);
        if (!planned.IsSuccess)
        {
            return planned.Error!;
        }

        var plan = planned.Value!;
        // BF-05.1: without a refund method nothing is paid back now; the part the debt cannot take stays owed back and the Accountant is told (MSG-SALE-18).
        var keptOwedBack = request.Refund?.Method is null;
        if (keptOwedBack)
        {
            plan = plan with { Split = plan.Split.KeptOwedBack(), DebtAfter = plan.DebtAfter - plan.Split.RefundPart };
        }

        var refundInvalid = await refundVouchers.InvalidFieldsAsync(request.Refund, plan.Split.RefundPart, cancellationToken);
        if (refundInvalid.Count > 0)
        {
            return AppError.InvalidFields(refundInvalid);
        }

        var customer = invoice.Customer!;
        var now = timeProvider.GetUtcNow();
        var today = BusinessClock.ToBusinessDate(now);
        var adjustment = new SalesPriceAdjustment
        {
            // Taken once the cut is valid and confirmed, so a refused request spends no number.
            Code = SalesDocumentCodes.PriceAdjustmentCode(await numbers.NextAsync(DocumentSequenceKeys.SalesPriceAdjustment, cancellationToken)),
            ClaimId = claim.Id,
            InvoiceId = invoice.Id,
            CustomerId = customer.Id,
            AdjustmentDate = today,
            Reason = reason,
            Amount = plan.Amount,
            DebtPart = plan.Split.DebtPart,
            RefundPart = plan.Split.RefundPart,
            RecordedByAccountId = currentUser.AccountId!.Value,
        };
        adjustments.Add(adjustment);

        var totalBefore = invoice.Total;
        invoice.PriceCutTotal = plan.PriceCutTotal;
        invoice.Total = plan.Total;
        invoice.LastCorrectionKind = SalesInvoiceCorrectionKind.PriceCutAfterClaim;
        invoice.LastCorrectedAt = now;
        invoice.LastCorrectionReason = reason;
        invoices.AddPriceCut(new SalesInvoicePriceCut
        {
            InvoiceId = invoice.Id, Amount = plan.Amount, CutDate = today, Reason = reason, EnteredByAccountId = currentUser.AccountId!.Value, PriceAdjustmentId = adjustment.Id,
        });
        trimmer.Apply(plan.Trim);
        // The invoice and the profile join the save: a correction, a cancellation or a payment at the same moment makes one side fail, so the figures shown are not stale.
        unitOfWork.MarkChanged(invoice);
        unitOfWork.MarkChanged(customer);

        var voucher = await refundVouchers.StageAsync(customer, plan.Split.RefundPart, request.Refund, adjustment.Code, null, adjustment.Id, cancellationToken);
        claimResolutions.Resolve(claim, nameof(SalesPriceAdjustment), adjustment.Code);
        if (keptOwedBack)
        {
            await owedBack.NotifyAsync(invoice, [new CustomerDebtAfterChange(customer, plan.DebtAfter)], PriceCutActionText, cancellationToken);
        }
        audit.Record(new AuditEntry(RecordedAction, SalesPriceAdjustmentRules.RecordType)
        {
            RecordId = adjustment.Id,
            RecordCode = adjustment.Code,
            ZoneId = invoice.ZoneId,
            Reason = reason,
            After = new
            {
                InvoiceId = invoice.Id, InvoiceCode = invoice.Code, ClaimId = claim.Id, ClaimCode = claim.Code, adjustment.Amount, adjustment.DebtPart, adjustment.RefundPart,
                VoucherCode = voucher?.Code, TotalBefore = totalBefore, TotalAfter = invoice.Total, DebtAfter = plan.DebtAfter, AdvanceTrimmed = plan.Trim.Trimmed,
            },
        });
        // The same event as a price cut entered in SALE-07, so the history of the invoice shows it.
        audit.Record(new AuditEntry(SalesInvoiceCorrectionWriter.CorrectedAction, SalesInvoiceWriter.RecordType)
        {
            RecordId = invoice.Id,
            RecordCode = invoice.Code,
            ZoneId = invoice.ZoneId,
            Reason = reason,
            After = new
            {
                Kind = SalesInvoiceCorrectionKind.PriceCutAfterClaim, Date = today, TotalBefore = totalBefore, TotalAfter = invoice.Total, PriceCutAmount = plan.Amount, AdjustmentCode = adjustment.Code,
            },
        });

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // A second adjustment of the claim lost the race (the filtered unique index): the claim is Resolved by the first.
            return QualityClaimRules.WrongStatus(statusCatalog.DisplayNameOf(StatusIds.QualityClaim.Resolved));
        }

        var saved = UserMessages.Saved(SalesPriceAdjustmentRules.ObjectName);
        return new SalesPriceAdjustmentSaved(await views.ViewAsync(adjustment.Id, cancellationToken), plan.DebtAfter, CustomerDebtMath.OwedBack(plan.DebtAfter), saved.Text, saved.Code);
    }

    /// <summary>Owner only. 404, 409 MSG-GEN-09 when already cancelled, 409 MSG-SALE-20 when the invoice has a sales return, MSG06 when stale, 400 for a missing reason.</summary>
    public async Task<Result<SalesPriceAdjustmentView>> CancelAsync(Guid adjustmentId, CancelSalesPriceAdjustmentRequest request, CancellationToken cancellationToken)
    {
        var adjustment = await adjustments.GetForEditAsync(adjustmentId, cancellationToken);
        if (adjustment is null)
        {
            return AppError.NotFound;
        }

        if (!adjustment.IsStanding)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"{SalesPriceAdjustmentRules.ObjectName} {adjustment.Code}", "Cancelled"));
        }

        if (await rowVersions.CheckAsync(adjustment, request.RowVersion, cancellationToken) is { } stale)
        {
            return stale;
        }

        if (CustomerPaymentRules.Reason(request.Reason) is not { } reason)
        {
            return AppError.Invalid("Reason");
        }

        var invoice = adjustment.Invoice;
        if (await returnsOfInvoices.HasSalesReturnAsync(invoice.Id, cancellationToken))
        {
            return AppError.Conflict(UserMessages.InvoiceHasSalesReturn(invoice.Code));
        }

        var totalBefore = invoice.Total;
        var (priceCutTotal, total) = SalesPriceAdjustmentRules.AfterCutCancelled(invoice, adjustment.Amount);
        if (!InvoiceMoney.TotalsFit(invoice.Subtotal, total, priceCutTotal, invoice.VatTotal))
        {
            return AppError.Invalid("Total");
        }

        unitOfWork.MarkChanged(invoice);
        unitOfWork.MarkChanged(adjustment.Customer);
        invoice.PriceCutTotal = priceCutTotal;
        invoice.Total = total;
        foreach (var cut in invoice.PriceCuts.Where(c => c.PriceAdjustmentId == adjustment.Id).ToList())
        {
            invoices.RemovePriceCut(cut);
        }

        adjustment.CancelledAt = timeProvider.GetUtcNow();
        adjustment.CancelledByAccountId = currentUser.AccountId;
        adjustment.CancelReason = reason;
        var voucher = await refundVouchers.CancelOfAdjustmentAsync(adjustment.Id, reason, cancellationToken);
        await claimResolutions.ReopenAsync(adjustment.ClaimId, nameof(SalesPriceAdjustment), adjustment.Code, reason, cancellationToken);
        audit.Record(new AuditEntry(CancelledAction, SalesPriceAdjustmentRules.RecordType)
        {
            RecordId = adjustment.Id,
            RecordCode = adjustment.Code,
            ZoneId = invoice.ZoneId,
            Reason = reason,
            Before = new { Status = "Recorded" },
            After = new
            {
                Status = "Cancelled", adjustment.InvoiceId, adjustment.Amount, adjustment.DebtPart, adjustment.RefundPart, CancelledVoucherCode = voucher?.Code, TotalBefore = totalBefore, TotalAfter = invoice.Total,
            },
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var view = await views.ViewAsync(adjustment.Id, cancellationToken);
        var saved = UserMessages.Saved(SalesPriceAdjustmentRules.ObjectName);
        return view with { Message = saved.Text, MessageCode = saved.Code };
    }

    // The claim that must be Accepted with a price cut offer, and its invoice: Completed, with a customer and no sales return.
    private async Task<Result<Target>> LoadAsync(Guid claimId, CancellationToken cancellationToken)
    {
        var claim = await claimResolutions.LoadAsync(claimId, null, QualityClaimOffer.PriceCutWholeInvoice, cancellationToken);
        if (!claim.IsSuccess)
        {
            return claim.Error!;
        }

        var invoice = await invoices.GetForSendingAsync(claim.Value!.InvoiceId, cancellationToken);
        if (invoice is null)
        {
            return AppError.NotFound;
        }

        if (invoice.StatusId != StatusIds.SalesInvoice.Completed)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Sales invoice {invoice.Code}", statusCatalog.DisplayNameOf(invoice.StatusId)));
        }

        if (SalesInvoiceAllowedActions.HasSalesReturn(invoice))
        {
            return AppError.Conflict(UserMessages.InvoiceHasSalesReturn(invoice.Code));
        }

        // A claim is sent by a trader on the invoice of the profile, so the invoice has a customer; anything else is not a price cut.
        return invoice.Customer is null ? AppError.Invalid("Customer") : new Target(claim.Value!, invoice);
    }

    private async Task<Result<CutPlan>> PlanAsync(QualityClaim claim, SalesInvoice invoice, decimal? requested, bool forWrite, CancellationToken cancellationToken)
    {
        if (SalesPriceAdjustmentRules.ValidAmount(requested, claim.OfferAmount, invoice.Total) is not { } amount)
        {
            return AppError.Invalid("Amount");
        }

        var (priceCutTotal, total) = SalesPriceAdjustmentRules.AfterCut(invoice, amount);
        if (total < 0m || !InvoiceMoney.TotalsFit(invoice.Subtotal, total, priceCutTotal, invoice.VatTotal))
        {
            return AppError.Invalid("Amount");
        }

        var customerId = invoice.CustomerId!.Value;
        var reading = forWrite ? await debts.AllocationAsync(customerId, cancellationToken) : await debts.SnapshotAsync(customerId, cancellationToken);
        var trim = await trimmer.PlanAsync(invoice, total, cancellationToken);
        var split = SalesRefundMath.Split(amount, reading.DebtApartFromReserved, trim.ReservedGain);
        return new CutPlan(amount, split, trim, reading.Debt, SalesRefundMath.DebtAfter(reading.Debt, amount, split.RefundPart), priceCutTotal, total);
    }
}
