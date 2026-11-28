using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Purchasing;

namespace OMTS.Application.Features.Sales.Invoices;

/// <summary>The invoice code kept for a sale paid by transfer and the VietQR code of the amount, made for the receiving bank account with the invoice code as the transfer content.</summary>
/// <param name="Code">The invoice code: the transfer content now, the code of the invoice when it is saved.</param>
/// <param name="ReceivedAmount">What already arrived with this code and no invoice yet.</param>
public sealed record SalesInvoiceTransferQr(string Code, VietQrView Qr, decimal ReceivedAmount);

/// <summary>What arrived by transfer with an invoice code: <paramref name="ReceivedAmount"/> waits for the invoice (none saved yet); <paramref name="InvoiceSaved"/> once an invoice holds the code.</summary>
public sealed record SalesInvoiceTransferReceived(string Code, decimal ReceivedAmount, bool InvoiceSaved);

/// <param name="Code">The code kept earlier for the same sale (the amount changed); null takes the next invoice code.</param>
public sealed record SalesInvoiceTransferQrRequest(decimal? Amount, string? Code = null);

/// <summary>
/// "Chuyển khoản" at the port, like the KiotViet sale screen: the VietQR code shows in the payment panel before the sale is saved. The invoice code is kept now and is the transfer content; a transfer that
/// arrives before the invoice waits without a customer with that code (BankTransferNoticeService), and the invoice takes it when it is saved, so nothing waits on the server.
/// </summary>
public sealed class SalesInvoiceTransferService(
    SalesInvoiceCodeService codes, ISalesInvoiceRepository invoices, ICustomerPaymentRepository payments, ICooperativeRepository cooperatives, ZoneAccessGuard zoneAccess)
{
    public async Task<Result<SalesInvoiceTransferQr>> QrAsync(SalesInvoiceTransferQrRequest request, CancellationToken cancellationToken)
    {
        if ((await zoneAccess.PermittedZonesAsync(PermissionFunctions.SalesInvoices, PermissionAction.Create, cancellationToken)).IsEmpty)
        {
            return AppError.Forbidden;
        }

        if (request.Amount is not { } amount || amount <= 0m || !InvoiceMoney.IsWholeAmount(amount))
        {
            return AppError.Invalid("Amount");
        }

        var typed = DocumentCodes.Typed(request.Code);
        if (!DocumentCodes.TypedAllowed(request.Code) || typed?.Length > SalesInvoiceEntryReader.MaxVietQrCodeLength)
        {
            return AppError.Invalid("Code");
        }

        if (typed is not null && await codes.DuplicateAsync(typed, null, cancellationToken) is { } taken)
        {
            return taken;
        }

        var account = (await cooperatives.GetCurrentAsync(cancellationToken))?.BankAccount;
        if (account is null)
        {
            // MSG-SALE-13: a transfer needs the receiving bank account the bank notifications come from.
            return AppError.Conflict(UserMessages.VietQrNeedsReceivingAccount);
        }

        var code = typed ?? await codes.NextAsync(cancellationToken);
        var received = (await payments.ReceivedWithoutInvoiceAsync([code], cancellationToken)).GetValueOrDefault(code);
        return new SalesInvoiceTransferQr(code, PendingSaleViews.VietQr(account, amount, code)!, received);
    }

    /// <summary>Polled by the sale screen every few seconds: once enough arrived, the screen saves the sale by itself.</summary>
    public async Task<Result<SalesInvoiceTransferReceived>> ReceivedAsync(string? code, CancellationToken cancellationToken)
    {
        if ((await zoneAccess.PermittedZonesAsync(PermissionFunctions.SalesInvoices, PermissionAction.Create, cancellationToken)).IsEmpty)
        {
            return AppError.Forbidden;
        }

        var typed = DocumentCodes.Typed(code);
        if (typed is null || !DocumentCodes.TypedAllowed(code))
        {
            return AppError.Invalid("Code");
        }

        var received = (await payments.ReceivedWithoutInvoiceAsync([typed], cancellationToken)).GetValueOrDefault(typed);
        return new SalesInvoiceTransferReceived(typed, received, await invoices.FindByCodeAsync(typed, cancellationToken) is not null);
    }
}
