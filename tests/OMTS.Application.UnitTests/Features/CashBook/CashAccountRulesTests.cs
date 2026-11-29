using OMTS.Application.Features.CashBook;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.CashBook;

/// <summary>The account number of a bank account of the cash book is the one the VietQR code takes: 1 to 19 letters or digits.</summary>
public class CashAccountRulesTests
{
    private static SaveCashAccountRequest Account(CashAccountKind kind, string number) =>
        new(kind, kind == CashAccountKind.Bank ? "970436" : null, kind == CashAccountKind.EWallet ? "MoMo" : null, number, "HTX DEMO");

    [Theory]
    [InlineData("9704360000123")]
    [InlineData("DEMO00000001")]
    [InlineData("a")]
    [InlineData("1234567890123456789")] // 19
    public void A_bank_account_number_is_one_to_19_letters_or_digits(string number) =>
        Assert.Empty(CashBookRules.InvalidAccount(Account(CashAccountKind.Bank, number), "Vietcombank"));

    [Theory]
    [InlineData("12345678901234567890")] // 20
    [InlineData("1234 5678")]
    [InlineData("1234-5678")]
    [InlineData("12.34")]
    [InlineData("")]
    public void A_bank_account_number_with_a_space_a_sign_or_more_than_19_characters_is_refused(string number) =>
        Assert.Equal(["Account number"], CashBookRules.InvalidAccount(Account(CashAccountKind.Bank, number), "Vietcombank"));

    [Fact]
    public void An_e_wallet_may_still_be_named_by_something_other_than_a_bank_number() =>
        Assert.Empty(CashBookRules.InvalidAccount(Account(CashAccountKind.EWallet, "momo-0912.345"), null));
}
