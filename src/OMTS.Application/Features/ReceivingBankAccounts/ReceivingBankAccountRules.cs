using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OMTS.Application.Common.Interfaces.Payments;
using OMTS.Application.Common.Validation;
using OMTS.Domain.Entities.CashBook;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.ReceivingBankAccounts;

/// <summary>The checks of BR-DEBT-01 on the cash account chosen to receive VietQR payments: the bank from the list, the VietQR format of the number, a holder name.</summary>
public static partial class ReceivingBankAccountRules
{
    /// <summary>The field of a request that names a cash account that cannot be the receiving account.</summary>
    public const string CashAccountField = "Cash account";

    /// <summary>The length of the column; a real holder name is far shorter.</summary>
    public const int MaxAccountHolderName = 200;

    /// <summary>
    /// "The format that VietQR accepts": 1 to 19 letters or digits, the beneficiary number of NAPAS, with no spaces. The SRS
    /// names no rule of its own (PM question). Case is kept: the bank decides whether it matters. It is also what may be typed for a bank account number in the cash book and on a customer
    /// profile (the demo account is DEMO00000001).
    /// </summary>
    public static bool IsValidAccountNumber(string? number) => number is not null && AccountNumberPattern().IsMatch(number);

    /// <summary>
    /// The account the Payment Notification Service is asked to accept, read from a cash account (the cash book is where bank accounts are kept): the bank from the list, a number the VietQR code
    /// takes and a holder name, the holder in capitals as banks print it. Null when the cash account cannot receive VietQR payments: an e-wallet, one with no bank of the list, a number or a holder
    /// name that is not valid. An inactive account is refused by the caller, which names the other reason.
    /// </summary>
    public static ReceivingAccountToAccept? Of(CashAccount account)
    {
        var bank = account.Kind == CashAccountKind.Bank ? BankCatalog.FindByBin(account.BankBin) : null;
        var number = account.AccountNumber.Trim();
        // A bank detail is refused rather than changed unseen: a control, format or line-break character inside the name would show the MSG-DEBT-01 question in another order than the name sent to the service.
        var entered = account.HolderName.Trim();
        var holder = DisplayNames.Normalize(entered);
        if (bank is null || !IsValidAccountNumber(number) || holder.Length is 0 or > MaxAccountHolderName || entered.EnumerateRunes().Any(HidesWhatIsRead) || HasNothingToRead(holder))
        {
            return null;
        }

        return new ReceivingAccountToAccept(bank.Bin, bank.ShortName, number, holder.ToUpperInvariant());
    }

    private static bool HidesWhatIsRead(Rune rune) => Rune.GetUnicodeCategory(rune)
        is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    // Empty, or only marks with no letter to sit on: the name is missing (BR-DEBT-01). An emoji does count as something to read.
    private static bool HasNothingToRead(string name) => name.EnumerateRunes().All(rune =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);

    [GeneratedRegex(@"\A[0-9A-Za-z]{1,19}\z")]
    private static partial Regex AccountNumberPattern();
}
