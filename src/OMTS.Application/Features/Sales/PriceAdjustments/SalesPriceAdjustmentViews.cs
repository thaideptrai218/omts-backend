using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Sales.Invoices;

namespace OMTS.Application.Features.Sales.PriceAdjustments;

/// <summary>The price adjustment as the API shows it: its split, the voucher of its refund and what the caller may do with it.</summary>
public sealed class SalesPriceAdjustmentViews(ISalesPriceAdjustmentRepository adjustments, ICustomerPaymentRepository customerPayments, ZoneAccessGuard zoneAccess)
{
    /// <summary>The adjustment, read back as saved: the caller has already decided who may see it.</summary>
    public async Task<SalesPriceAdjustmentView> ViewAsync(Guid adjustmentId, CancellationToken cancellationToken)
    {
        var found = await adjustments.GetDetailAsync(adjustmentId, cancellationToken);
        var voucher = await customerPayments.GetRefundVoucherOfAdjustmentAsync(found!.Id, cancellationToken);
        var invoice = found.Invoice;
        var canCancel = found.IsStanding && await zoneAccess.IsCooperativeOwnerAsync(cancellationToken);
        return new SalesPriceAdjustmentView(
            found.Id, found.Code, found.ClaimId, found.Claim.Code, found.InvoiceId, invoice.Code, invoice.SalesOrder is { } order ? new SalesInvoiceOrderRef(order.Id, order.Code) : null,
            new SalesPriceAdjustmentCustomerRef(found.Customer.Id, found.Customer.Code, found.Customer.Name), invoice.Zone.Code, found.AdjustmentDate, found.Reason, found.Amount, found.DebtPart,
            found.RefundPart, voucher?.Id, voucher?.Code, invoice.Total, !found.IsStanding, found.CancelledAt, found.CancelReason, canCancel, RowVersionGuard.Encode(found.RowVersion));
    }

    /// <summary>The adjustment for whoever views the claims of the invoice's zone (the Owner, a Zone Manager of that zone): another zone answers 403 MSG-GEN-08.</summary>
    public async Task<Result<SalesPriceAdjustmentView>> GetAsync(Guid adjustmentId, CancellationToken cancellationToken)
    {
        var found = await adjustments.GetDetailAsync(adjustmentId, cancellationToken);
        if (found is null)
        {
            return AppError.NotFound;
        }

        return await zoneAccess.AllowsAsync(PermissionFunctions.QualityClaims, PermissionAction.View, found.Invoice.ZoneId, cancellationToken)
            ? await ViewAsync(adjustmentId, cancellationToken)
            : AppError.Forbidden;
    }
}
