using Microsoft.EntityFrameworkCore;
using OMTS.Domain.Entities.CashBook;
using OMTS.Domain.Enums;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Infrastructure;

/// <summary>The receiving bank account as DEBT-01 leaves it: a Bank account of the cash book that the cooperative points at.</summary>
internal static class ReceivingAccountDbKit
{
    /// <summary>Finds or adds the Bank account of this bank and number in the cash book and makes it the receiving account of the (only) cooperative; the caller saves.</summary>
    public static CashAccount SetReceivingAccount(this OmtsDbContext db, string bankBin, string bankName, string number, string holder)
    {
        var account = db.CashAccounts.FirstOrDefault(a => a.Kind == CashAccountKind.Bank && a.BankBin == bankBin && a.AccountNumber == number);
        if (account is null)
        {
            account = new CashAccount { Kind = CashAccountKind.Bank, BankBin = bankBin, ProviderName = bankName, AccountNumber = number, HolderName = holder, IsActive = true };
            db.CashAccounts.Add(account);
        }

        var cooperative = db.Cooperatives.OrderBy(c => c.CreatedAt).First();
        cooperative.ReceivingCashAccountId = account.Id;
        cooperative.ReceivingAcceptedAt = DateTimeOffset.UtcNow;
        return account;
    }
}
