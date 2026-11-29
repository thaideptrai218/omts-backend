namespace OMTS.Application.Features.ReceivingBankAccounts;

/// <summary>One bank of the list of banks.</summary>
public sealed record BankView(string Bin, string ShortName, string Name);

/// <param name="CashAccountId">The Bank account of the cash book that is the receiving account.</param>
/// <param name="BankName">The short name of the bank.</param>
/// <param name="AcceptedAt">When the Payment Notification Service accepted the account.</param>
public sealed record ReceivingBankAccountDetails(
    Guid CashAccountId, string BankBin, string BankName, string AccountNumber, string AccountHolderName, DateTimeOffset AcceptedAt);

/// <param name="Account">Null when none is set yet.</param>
/// <param name="RowVersion">The version of the cooperative record, also when no account is set.</param>
public sealed record ReceivingBankAccountView(ReceivingBankAccountDetails? Account, string RowVersion);

/// <param name="CashAccountId">An active Bank account of the cash book with a bank of the list; the account is added and edited in Sổ quỹ only.</param>
/// <param name="ConfirmAccount">The answer Yes to MSG-DEBT-01. Without it nothing is saved and the API asks the question.</param>
public sealed record SaveReceivingBankAccountRequest(
    Guid? CashAccountId,
    bool ConfirmAccount,
    string? RowVersion);

/// <param name="Message">MSG-GEN-05.</param>
/// <param name="MessageCode">The code of <paramref name="Message"/>.</param>
public sealed record ReceivingBankAccountSaved(ReceivingBankAccountView ReceivingBankAccount, string Message, string MessageCode);
