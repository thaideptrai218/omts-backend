using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Purchasing.Payments;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.Features.Sales.Payments;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Refunds;

/// <summary>
/// The payment voucher of a refund (the cash book "Chi tiền khách hàng"): a Completed customer payment of kind PaidBack that names the sales return or the price adjustment it belongs to, so it
/// is found, and cancelled, with it. It counts in the customer debt like any money paid back and enters the cash book at once. Everything joins the unit of work of the caller.
/// </summary>
public sealed class SalesRefundVouchers(
    ICustomerPaymentRepository payments,
    ICashAccountRepository cashAccounts,
    CustomerPaymentCodeService codes,
    CustomerPaymentStatusChanges statusChanges,
    AuditLogService audit,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    /// <summary>
    /// The invalid fields (MSG-GEN-01) of the refund input when <paramref name="refundPart"/> is above 0; none otherwise, as then nothing is paid back and the input is ignored. The method is Cash or
    /// OtherTransfer; a transfer may name its bank reference and the Bank account it was paid from.
    /// </summary>
    public async Task<List<string>> InvalidFieldsAsync(SalesRefundInput? refund, decimal refundPart, CancellationToken cancellationToken)
    {
        var invalid = new List<string>();
        if (refundPart <= 0m)
        {
            return invalid;
        }

        if (refund?.Method is not (CustomerPaymentMethod.Cash or CustomerPaymentMethod.OtherTransfer))
        {
            invalid.Add("Refund method");
            return invalid;
        }

        if (refund.Method == CustomerPaymentMethod.Cash)
        {
            if (refund.CashAccountId is not null)
            {
                invalid.Add("Refund cash account");
            }

            return invalid;
        }

        if (CustomerPaymentRules.Trimmed(refund.BankReference)?.Length > SupplierPaymentRules.MaxBankReferenceLength)
        {
            invalid.Add("Refund bank reference");
        }

        if (refund.CashAccountId is { } accountId
            && (await cashAccounts.GetForEditAsync(accountId, cancellationToken) is not { IsActive: true, Kind: CashAccountKind.Bank }))
        {
            invalid.Add("Refund cash account");
        }

        return invalid;
    }

    /// <summary>Records the voucher of a refund above 0, Completed, paid now; null when there is nothing to pay back. The input was checked by <see cref="InvalidFieldsAsync"/>.</summary>
    /// <param name="sourceCode">The code of the return or the price adjustment: the note of the voucher.</param>
    public async Task<CustomerPayment?> StageAsync(
        Customer customer, decimal refundPart, SalesRefundInput? refund, string sourceCode, Guid? salesReturnId, Guid? priceAdjustmentId, CancellationToken cancellationToken)
    {
        if (refundPart <= 0m)
        {
            return null;
        }

        var method = refund!.Method!.Value;
        var me = currentUser.AccountId!.Value;
        var now = timeProvider.GetUtcNow();
        var paidAt = now.ToOffset(BusinessClock.UtcOffset);
        var payment = new CustomerPayment
        {
            Code = await codes.NextAsync(cancellationToken),
            CustomerId = customer.Id,
            Customer = customer,
            Kind = CustomerPaymentKind.PaidBack,
            PaymentDate = BusinessClock.ToBusinessDate(paidAt),
            PaidAt = paidAt,
            Amount = refundPart,
            Method = method,
            BankReference = method == CustomerPaymentMethod.OtherTransfer ? CustomerPaymentRules.Trimmed(refund.BankReference) : null,
            CashAccountId = method == CustomerPaymentMethod.OtherTransfer ? refund.CashAccountId : null,
            CollectedByAccountId = me,
            RecordedByAccountId = me,
            Note = sourceCode,
            SalesReturnId = salesReturnId,
            SalesPriceAdjustmentId = priceAdjustmentId,
            StatusId = StatusIds.CustomerPayment.Completed,
            ConfirmedByAccountId = me,
            ConfirmedAt = now,
        };
        payments.Add(payment);
        audit.Record(new AuditEntry(SalesInvoiceWriter.PaymentRecordedAction, SalesInvoiceWriter.PaymentRecordType)
        {
            RecordId = payment.Id,
            RecordCode = payment.Code,
            After = new
            {
                payment.Kind, payment.CustomerId, payment.Amount, payment.PaymentDate, payment.PaidAt, payment.Method, payment.BankReference, payment.CashAccountId, payment.Note,
                payment.SalesReturnId, payment.SalesPriceAdjustmentId,
            },
        });
        return payment;
    }

    /// <summary>Cancels the voucher that is still standing, with the reason of the cancellation of its return or price adjustment; it then counts nowhere. Returns it, or null when there was none.</summary>
    public async Task<CustomerPayment?> CancelOfReturnAsync(Guid salesReturnId, string reason, CancellationToken cancellationToken) =>
        Cancel(await payments.GetRefundOfReturnForEditAsync(salesReturnId, cancellationToken), reason);

    public async Task<CustomerPayment?> CancelOfAdjustmentAsync(Guid priceAdjustmentId, string reason, CancellationToken cancellationToken) =>
        Cancel(await payments.GetRefundOfAdjustmentForEditAsync(priceAdjustmentId, cancellationToken), reason);

    private CustomerPayment? Cancel(CustomerPayment? voucher, string reason)
    {
        if (voucher is not null)
        {
            statusChanges.Cancel(voucher, reason);
        }

        return voucher;
    }
}
