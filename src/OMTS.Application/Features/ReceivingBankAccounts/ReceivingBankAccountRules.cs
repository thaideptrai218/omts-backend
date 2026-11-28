using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OMTS.Application.Common.Interfaces.Payments;
using OMTS.Application.Common.Validation;

namespace OMTS.Application.Features.ReceivingBankAccounts;

/// <summary>The checks of BR-DEBT-01: the bank from the list, the VietQR format of the number, a holder name.</summary>
public static partial class ReceivingBankAccountRules
{
    public const string BankField = "Bank";
    public const string AccountNumberField = "Account number";
    public const string AccountHolderField = "Account holder name";

    /// <summary>The length of the column; a real holder name is far shorter.</summary>
    public const int MaxAccountHolderName = 200;

    /// <summary>
    /// "The format that VietQR accepts": 1 to 19 letters or digits, the beneficiary number of NAPAS, with no spaces. The SRS
    /// names no rule of its own (PM question). Case is kept: the bank decides whether it matters.
    /// </summary>
    public static bool IsValidAccountNumber(string? number) => number is not null && AccountNumberPattern().IsMatch(number);

    /// <summary>
    /// What a user may type from now on: 1 to 19 digits (tester report of 28/11/2026: a bank account number takes no letters).
    /// <see cref="IsValidAccountNumber"/> stays wider so that an account stored before keeps its VietQR codes.
    /// </summary>
    public static bool IsEnterableAccountNumber(string? number) => IsValidAccountNumber(number) && number!.All(char.IsAsciiDigit);

    /// <summary>The normalised account (holder name in capitals, as banks print it) and every invalid field, in form order.</summary>
    public static (ReceivingAccountToAccept Account, IReadOnlyList<string> Invalid) Read(SaveReceivingBankAccountRequest request)
    {
        var invalid = new List<string>();

        var bank = BankCatalog.FindByBin(request.BankBin?.Trim());
        if (bank is null)
        {
            invalid.Add(BankField);
        }

        var number = request.AccountNumber?.Trim() ?? string.Empty;
        if (!IsEnterableAccountNumber(number))
        {
            invalid.Add(AccountNumberField);
        }

        // A bank detail is refused rather than changed unseen: a control, format or line-break character inside the name is
        // MSG-GEN-01. A direction mark, for one, shows the MSG-DEBT-01 question in another order than the name sent to the service.
        var entered = request.AccountHolderName?.Trim() ?? string.Empty;
        var holder = DisplayNames.Normalize(entered);
        if (holder.Length > MaxAccountHolderName || entered.EnumerateRunes().Any(HidesWhatIsRead) || HasNothingToRead(holder))
        {
            invalid.Add(AccountHolderField);
        }

        return (new ReceivingAccountToAccept(bank?.Bin ?? string.Empty, bank?.ShortName ?? string.Empty, number, holder.ToUpperInvariant()), invalid);
    }

    private static bool HidesWhatIsRead(Rune rune) => Rune.GetUnicodeCategory(rune)
        is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    // Empty, or only marks with no letter to sit on: the name is missing (BR-DEBT-01). An emoji does count as something to read.
    private static bool HasNothingToRead(string name) => name.EnumerateRunes().All(rune =>
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);

    [GeneratedRegex(@"\A[0-9A-Za-z]{1,19}\z")]
    private static partial Regex AccountNumberPattern();
}
