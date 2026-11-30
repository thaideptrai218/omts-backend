using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Payments;
using OMTS.Infrastructure.Payments.Checkout;

namespace OMTS.Infrastructure.Payments;

/// <summary>
/// <c>Payments:Provider = PayOS</c>: the receiving bank account is locked to the one account linked to the payOS channel
/// (<c>Checkout:PayOsBankBin</c> + <c>Checkout:PayOsAccountNumber</c>), because payOS only reports the transfers into that account.
/// Any other account is refused (MSG-DEBT-02); no linked account configured means no account can be accepted yet.
/// </summary>
internal sealed class PayOsPaymentNotificationService(IOptions<CheckoutOptions> checkout) : IPaymentNotificationService
{
    public Task<AccountAcceptanceResult> AcceptAccountAsync(ReceivingAccountToAccept account, CancellationToken cancellationToken = default)
    {
        var linked = checkout.Value.LinkedAccount;
        if (linked is null)
        {
            return Task.FromResult(AccountAcceptanceResult.Unavailable("PAYOS_ACCOUNT_NOT_CONFIGURED"));
        }

        var same = string.Equals(account.BankBin.Trim(), linked.BankBin, StringComparison.Ordinal)
            && string.Equals(account.AccountNumber.Trim(), linked.AccountNumber, StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(same ? AccountAcceptanceResult.Accepted : AccountAcceptanceResult.Rejected("NOT_THE_PAYOS_ACCOUNT"));
    }
}
