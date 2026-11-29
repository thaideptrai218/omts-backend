using OMTS.Application.Common.Messages;
using OMTS.Application.Features.CashBook;
using OMTS.Application.Features.ReceivingBankAccounts;
using OMTS.Domain.Enums;

namespace OMTS.Infrastructure.Bootstrap.Demo;

/// <summary>
/// DEBT-01: a receiving bank account through the real service, with its real check by the Payment Notification Service. The
/// number is mostly zeros so that nobody takes it for a real account. An account already set is not touched. No later step
/// needs the account, so when the service does not accept it (<c>Payments:Provider=None</c>, or a real provider that refuses
/// a fictional account) the step is skipped, and a later run tries again: nothing writes an account the service did not accept.
/// </summary>
internal sealed class DemoReceivingBankAccountStep : IDemoSeedStep
{
    public string Name => "receiving bank account";

    public async Task<int> RunAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var service = context.Get<ReceivingBankAccountService>();
        var current = DemoSeedContext.Ensure(await service.GetAsync(cancellationToken), "reading the receiving bank account");
        if (current.Account is not null)
        {
            return 0;
        }

        // Bank accounts live in the cash book: the demo account is made there, then chosen as the receiving one.
        var cashAccounts = context.Get<CashAccountService>();
        var existing = (await cashAccounts.ListAsync(CashAccountKind.Bank, includeInactive: false, cancellationToken))
            .FirstOrDefault(a => a.BankBin == "970436" && a.AccountNumber == "000000000001");
        var cashAccountId = existing?.Id ?? DemoSeedContext.Ensure(
            await cashAccounts.CreateAsync(new SaveCashAccountRequest(CashAccountKind.Bank, "970436", null, "000000000001", "HTX HAU VAN DON DEMO"), cancellationToken),
            "creating the demo bank account").Id;
        var saved = await service.SaveAsync(new SaveReceivingBankAccountRequest(cashAccountId, ConfirmAccount: true, current.RowVersion), cancellationToken);
        if (saved.Error?.Message.Code == MessageCodes.Debt02)
        {
            context.SkipReason = "the Payment Notification Service did not accept the account (MSG-DEBT-02). Set Payments:Provider=Fake in Development to have one.";
            return 0;
        }

        DemoSeedContext.Ensure(saved, "saving the receiving bank account");
        return 1;
    }
}
