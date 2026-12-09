using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Platform;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>The answer of the end of the sale says why a message to a customer with a phone number was not delivered.</summary>
public class SalesInvoiceSendFailureTests
{
    [Fact]
    public void A_sending_the_service_refused_gives_its_error_code()
    {
        var row = new Notification { DeliveryStatusId = StatusIds.MessageDelivery.NotSent, ProviderErrorCode = "NOT_CONFIGURED" };

        Assert.Equal("NOT_CONFIGURED", SalesInvoiceSendingService.FailureCodeOf(row, notSent: null));
    }

    [Fact]
    public void A_sent_message_has_no_failure()
    {
        var row = new Notification { DeliveryStatusId = StatusIds.MessageDelivery.Sent };

        Assert.Null(SalesInvoiceSendingService.FailureCodeOf(row, notSent: null));
    }

    [Fact]
    public void Nothing_to_send_is_told_by_its_own_message_not_by_a_failure_code()
    {
        var row = new Notification { DeliveryStatusId = StatusIds.MessageDelivery.NotSent, ProviderErrorCode = "NoPhoneNumber" };

        Assert.Null(SalesInvoiceSendingService.FailureCodeOf(row, UserMessages.InvoiceNotSent("HD000001", hasCustomerProfile: true)));
    }
}
