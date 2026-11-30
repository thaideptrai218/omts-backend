using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Payments;
using OMTS.Infrastructure.Payments;
using OMTS.Infrastructure.Payments.Checkout;

namespace OMTS.Infrastructure.UnitTests.Payments;

/// <summary>payOS reports only the transfers into the account of its channel, so that account is the only receiving bank account OMTS may accept.</summary>
public class PayOsPaymentNotificationServiceTests
{
    private static PayOsPaymentNotificationService Service(string bin, string number) =>
        new(Options.Create(new CheckoutOptions { PayOsBankBin = bin, PayOsAccountNumber = number }));

    private static ReceivingAccountToAccept Account(string bin, string number) => new(bin, "MBBank", number, "NGO NAM TRUNG");

    [Fact]
    public async Task The_account_of_the_payOS_channel_is_accepted()
    {
        var result = await Service("970422", "0333612888").AcceptAccountAsync(Account("970422", " 0333612888 "));
        Assert.Equal(AccountAcceptanceOutcome.Accepted, result.Outcome);
    }

    [Theory]
    [InlineData("970436", "0333612888")] // same number at another bank
    [InlineData("970422", "0333612889")] // another number at the same bank
    public async Task Any_other_account_is_refused(string bin, string number)
    {
        var result = await Service("970422", "0333612888").AcceptAccountAsync(Account(bin, number));
        Assert.Equal(AccountAcceptanceOutcome.Rejected, result.Outcome);
    }

    [Fact]
    public async Task Without_a_linked_account_nothing_can_be_accepted_yet()
    {
        var result = await Service("", "").AcceptAccountAsync(Account("970422", "0333612888"));
        Assert.Equal(AccountAcceptanceOutcome.Unavailable, result.Outcome);
    }
}
