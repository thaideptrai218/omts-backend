using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Sales.Customers;
using OMTS.Domain.Constants;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// Requests the Cooperative Owner records for customers who order by phone or in person rather than in the app (OMTS-223), next to those
/// traders send in it. Such a request then goes the way of one sent in the app: the work day plan, the response (SALE-03), the harvest and
/// the port. The Owner also cancels it when the customer calls it off (SALE-02); a request a trader sent stays the trader's to cancel.
/// Only the Owner (API filter).
/// </summary>
public sealed class CooperativePurchaseRequestService(
    IPurchaseRequestRepository requests,
    ICustomerRepository customers,
    TraderPurchaseRequestService placing,
    PurchaseRequestViews views,
    ICurrentUser currentUser,
    IStatusCatalog statusCatalog)
{
    /// <summary>
    /// SALE-01 for the chosen profile, which is in use and not merged; any profile, also one linked to a trader account, who then sees the
    /// request in My purchases. The price per cage is the one agreed on the phone, else the sale price of a cage. A retry with the same
    /// client operation answers the request it saved, even on a later day.
    /// </summary>
    public async Task<Result<PurchaseRequestRecorded>> PlaceAsync(PlaceCustomerPurchaseRequest entry, CancellationToken cancellationToken)
    {
        if (entry.CustomerId is not { } customerId || await customers.GetForEditAsync(customerId, cancellationToken) is not { } customer)
        {
            return AppError.Invalid("Customer");
        }

        if (customer.MergedIntoCustomerId is not null)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"{CustomerService.ObjectName} {customer.Name}", CustomerService.MergedStatus));
        }

        if (customer.StatusId != StatusIds.Usage.InUse)
        {
            return AppError.NotUsableChoice($"{CustomerService.ObjectName} {customer.Name}", statusCatalog.DisplayNameOf(customer.StatusId), "Customer");
        }

        var placed = await placing.PlaceForAsync(
            customer,
            new PlacePurchaseRequest(entry.ProductId, entry.RequestedCages, entry.PickupDate, entry.Note, entry.ClientOperationId, entry.PricePerCage),
            currentUser.AccountId!.Value,
            recordedByOwner: true,
            cancellationToken);
        return placed.IsSuccess ? await RecordedAsync(placed.Value.Request.Id, placed.Value.Replayed, cancellationToken) : placed.Error!;
    }

    /// <summary>
    /// SALE-02 for a request the Owner recorded, with a reason: the customer called it off. A request the trader sent in the app is refused
    /// (MSG-GEN-09): the Owner declines it instead, or the trader cancels it.
    /// </summary>
    public async Task<Result<PurchaseRequestView>> CancelAsync(Guid requestId, CancelPurchaseRequest entry, CancellationToken cancellationToken)
    {
        if (await requests.GetAsync(requestId, cancellationToken) is not { } request)
        {
            return AppError.NotFound;
        }

        if (request.PlacedByAccountId is null)
        {
            return PurchaseRequestRules.WrongStatus(PurchaseRequestRules.SentInAppStatus);
        }

        if (await placing.CancelForAsync(request, entry, currentUser.AccountId!.Value, reasonRequired: true, cancellationToken) is { } refused)
        {
            return refused;
        }

        return (await views.ForStaffAsync([request], cancellationToken))[0];
    }

    // Read again with its plan and its order, as the detail shows it: a retry may come after the plan was made.
    private async Task<PurchaseRequestRecorded> RecordedAsync(Guid requestId, bool replayed, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(requestId, cancellationToken)
            ?? throw new InvalidOperationException($"Purchase request {requestId} was saved but cannot be read.");
        var saved = UserMessages.Saved(PurchaseRequestRules.ObjectName);
        return new PurchaseRequestRecorded((await views.ForStaffAsync([request], cancellationToken))[0], saved.Text, saved.Code, replayed);
    }
}
