using OMTS.Application.Features.ReceivingBankAccounts;
using OMTS.Domain.Entities.CashBook;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.ReceivingBankAccounts;

/// <summary>A cash account can be the receiving account of the VietQR codes when it is a Bank account of the bank list, with a number and a holder name the VietQR code and the bank accept.</summary>
public class ReceivingBankAccountRulesTests
{
    private static CashAccount Bank(string? bin = "970436", string number = "DEMO00000001", string holder = "htx hau van don") => new()
    {
        Kind = CashAccountKind.Bank, BankBin = bin, ProviderName = "Vietcombank", AccountNumber = number, HolderName = holder, IsActive = true,
    };

    [Fact]
    public void A_bank_account_is_read_with_the_bank_of_the_list_and_the_holder_in_capitals()
    {
        var account = ReceivingBankAccountRules.Of(Bank())!;

        Assert.Equal(("970436", "DEMO00000001", "HTX HAU VAN DON"), (account.BankBin, account.AccountNumber, account.AccountHolderName));
        Assert.Equal(BankCatalog.FindByBin("970436")!.ShortName, account.BankName);
    }

    [Theory]
    [InlineData("1234567890123456789")]
    [InlineData("DEMO00000001")]
    public void The_account_number_is_one_to_19_letters_or_digits(string number) =>
        Assert.NotNull(ReceivingBankAccountRules.Of(Bank(number: number)));

    [Theory]
    [InlineData("12345678901234567890")]
    [InlineData("1234 5678")]
    [InlineData("1234-5678")]
    [InlineData("")]
    public void A_number_the_VietQR_code_does_not_take_cannot_be_the_receiving_account(string number) =>
        Assert.Null(ReceivingBankAccountRules.Of(Bank(number: number)));

    [Fact]
    public void An_e_wallet_a_bank_outside_the_list_and_an_account_with_no_holder_name_cannot_be_the_receiving_account()
    {
        var wallet = new CashAccount { Kind = CashAccountKind.EWallet, ProviderName = "MoMo", AccountNumber = "0912345678", HolderName = "HTX" };

        Assert.Null(ReceivingBankAccountRules.Of(wallet));
        Assert.Null(ReceivingBankAccountRules.Of(Bank(bin: "000000")));
        Assert.Null(ReceivingBankAccountRules.Of(Bank(bin: null)));
        Assert.Null(ReceivingBankAccountRules.Of(Bank(holder: "  ")));
    }

    [Fact]
    public void A_holder_name_with_a_hidden_control_character_is_refused_rather_than_changed_unseen() =>
        Assert.Null(ReceivingBankAccountRules.Of(Bank(holder: "HTX‮VAN")));
}
