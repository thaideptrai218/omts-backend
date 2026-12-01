using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.Features.Sales.Requests;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// SALE-01 and SALE-02 – what a trader does, always on the customer profile linked to the account (BR-ACCOUNT-04). A request of
/// another trader answers as not found. Requests of a profile merged into this one were re-pointed by the merge (SALE-04.3), so
/// they count as its own.
/// </summary>
public sealed class TraderPurchaseRequestService(
    IPurchaseRequestRepository requests,
    ICustomerRepository customers,
    IProductRepository products,
    PurchaseRequestNotifications notifications,
    PurchaseRequestViews views,
    IPurchaseRequestFulfilment fulfilment,
    PurchaseStaffingService staffing,
    PurchaseRequestHarvestPlans harvestPlans,
    SalesOrderFromRequestService orderFromRequest,
    IStatusCatalog statusCatalog,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    // A product outside its sale dates is not on sale that day, as the product list shows it.
    private const string NotOnSaleStatus = "not on sale on this day";

    /// <summary>
    /// SALE-01. The profile row is written too (<see cref="ICustomerReferences"/>): a merge at this moment conflicts, and so
    /// does a second tap on Send. A retry with the same client operation answers the request it saved, even on a later day. A
    /// product discontinued in the very moment of the save is not caught: the request names it, reserves nothing, and the Owner
    /// declines it. The request also makes a Draft order (see <see cref="SalesOrderFromRequestService"/>) and stays Awaiting response: the Owner still answers it.
    /// </summary>
    public async Task<Result<PurchaseRequestSaved>> PlaceAsync(Guid accountId, PlacePurchaseRequest entry, CancellationToken cancellationToken)
    {
        if (await customers.GetByAccountIdAsync(accountId, cancellationToken) is not { } customer)
        {
            return AppError.Forbidden;
        }

        var placed = await PlaceForAsync(customer, entry, accountId, recordedByOwner: false, cancellationToken);
        return placed.IsSuccess ? await SavedAsync(placed.Value.Request, placed.Value.Replayed, cancellationToken) : placed.Error!;
    }

    /// <summary>
    /// SALE-01 on a profile the caller found and checked: the trader's own, or one the Owner chose to record a request for a customer who
    /// orders by phone or in person (OMTS-223, <paramref name="recordedByOwner"/>). Such a request names the Owner who recorded it, makes a Draft
    /// order from the phone, and tells the other Owners. Answers the request saved, or the one a retry with the same operation saved.
    /// </summary>
    internal async Task<Result<(PurchaseRequest Request, bool Replayed)>> PlaceForAsync(
        Customer customer, PlacePurchaseRequest entry, Guid actorAccountId, bool recordedByOwner, CancellationToken cancellationToken)
    {
        var note = PurchaseRequestRules.CleanText(entry.Note);
        var operation = entry.ClientOperationId is { } given && given != Guid.Empty ? given : (Guid?)null;
        if (operation is { } operationId && await requests.FindOperationAsync(customer.Id, operationId, cancellationToken) is { } replay)
        {
            if (replay.ProductId != entry.ProductId || replay.RequestedCages != entry.RequestedCages || replay.PickupDate != entry.PickupDate || replay.Note != note
                || (entry.PricePerKg is { } offered && replay.PricePerKg != offered))
            {
                return AppError.Invalid("Client operation");
            }

            return (replay, true);
        }

        var product = entry.ProductId is { } productId ? await products.GetForEditAsync(productId, cancellationToken) : null;
        var invalid = new List<string>();
        if (product is null)
        {
            invalid.Add("Product");
        }

        if (!PurchaseRequestRules.IsCages(entry.RequestedCages))
        {
            invalid.Add("Requested cages");
        }

        var today = timeProvider.Today();
        if (entry.PickupDate is not { } pickupDate || pickupDate < today)
        {
            invalid.Add("Pickup date");
        }

        if (note?.Length > PurchaseRequestRules.MaxTextLength)
        {
            invalid.Add("Note");
        }

        if (entry.PricePerKg is not null && !PurchaseRequestRules.IsPricePerKg(entry.PricePerKg))
        {
            invalid.Add(PriceField);
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        if (product!.StatusId != StatusIds.Usage.InUse)
        {
            return AppError.NotUsableChoice($"Product {product.Name}", statusCatalog.DisplayNameOf(product.StatusId), "Product");
        }

        if (product.ValidFrom > today || product.ValidTo < today)
        {
            return AppError.NotUsableChoice($"Product {product.Name}", NotOnSaleStatus, "Product");
        }

        // The trader's price per kg, else the sale price of a cage (owner decision of 29/11/2026). A product with no price cannot make the
        // order the request makes: refused with the field, not left without an order.
        var pricePerKg = entry.PricePerKg ?? await orderFromRequest.ListPricePerKgAsync(product.Id, cancellationToken);
        if (await orderFromRequest.PriceRefusalAsync(product.Id, entry.RequestedCages!.Value, pricePerKg, cancellationToken) is { } unpriced)
        {
            return unpriced;
        }

        var request = new PurchaseRequest
        {
            CustomerId = customer.Id,
            Customer = customer,
            ProductId = product.Id,
            Product = product,
            ProductName = product.Name,
            RequestedCages = entry.RequestedCages!.Value,
            PricePerKg = pricePerKg,
            PickupDate = entry.PickupDate!.Value,
            Note = note,
            ClientOperationId = operation ?? Guid.NewGuid(),
            SentAt = timeProvider.GetUtcNow(),
            PlacedByAccountId = recordedByOwner ? actorAccountId : null,
        };
        request.Code = PurchaseRequestRules.CodeOf(request, today);
        requests.Add(request);
        unitOfWork.MarkChanged(customer);
        audit.Record(new AuditEntry("PurchaseRequest.Sent", PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            ActorAccountId = actorAccountId,
            After = new
            {
                Status = statusCatalog.CodeOf(request.StatusId), request.CustomerId, request.ProductId, ProductName = product.Name, request.RequestedCages, request.PricePerKg,
                request.PickupDate, request.Note, request.PlacedByAccountId,
            },
        });
        // The Owner does not enter the order again: the request becomes a Draft order of the customer in the same save, from the app or,
        // recorded by the Owner, from the phone.
        await orderFromRequest.CreateDraftAsync(request, actorAccountId, recordedByOwner ? SalesOrderSource.Phone : SalesOrderSource.App, cancellationToken);
        await notifications.NewRequestAsync(request, cancellationToken, recordedByOwner ? actorAccountId : null);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return (request, false);
    }

    /// <summary>
    /// SALE-02. The status comes first: a request that can no longer be cancelled answers its status whatever the form holds.
    /// A form read before the Owner answered gets MSG06, so the trader sees the response before cancelling. The shifts the staff
    /// agreed to are let go, unless one of them already checked in. The Draft order the request made is cancelled with it.
    /// </summary>
    public async Task<Result<TraderPurchaseRequestView>> CancelAsync(Guid accountId, Guid requestId, CancelPurchaseRequest entry, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(requestId, cancellationToken);
        if (request is null || request.Customer.AccountId != accountId)
        {
            return AppError.NotFound;
        }

        return await CancelForAsync(request, entry, accountId, reasonRequired: false, cancellationToken) is { } refused
            ? refused
            : (await views.ForTraderAsync([request], cancellationToken))[0];
    }

    /// <summary>
    /// SALE-02 on a request the caller found and may cancel: the trader's own, or one the Owner recorded (OMTS-223), whose cancel needs a
    /// reason (<paramref name="reasonRequired"/>). Null once saved.
    /// </summary>
    // The harvest plan of the request is released with it, which saves in the middle: one transaction, so a lost race or a refusal leaves nothing.
    internal Task<AppError?> CancelForAsync(PurchaseRequest request, CancelPurchaseRequest entry, Guid actorAccountId, bool reasonRequired, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => CancelForCoreAsync(request, entry, actorAccountId, reasonRequired, cancellationToken), refused => refused is null, cancellationToken);

    private async Task<AppError?> CancelForCoreAsync(PurchaseRequest request, CancelPurchaseRequest entry, Guid actorAccountId, bool reasonRequired, CancellationToken cancellationToken)
    {
        if (!PurchaseRequestRules.AllowsCancel(request.StatusId))
        {
            return PurchaseRequestRules.WrongStatus(statusCatalog.DisplayNameOf(request.StatusId));
        }

        if ((await fulfilment.FulfilledAmongAsync([request.Id], cancellationToken)).Contains(request.Id))
        {
            return PurchaseRequestRules.WrongStatus(PurchaseRequestRules.FulfilledStatus);
        }

        if (await rowVersions.CheckAsync(request, entry.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var reason = PurchaseRequestRules.CleanText(entry.Reason);
        if ((reasonRequired && reason is null) || reason?.Length > PurchaseRequestRules.MaxTextLength)
        {
            return AppError.Invalid("Reason");
        }

        if (await staffing.CanReleaseAsync(request, cancellationToken) is { } worked)
        {
            return worked;
        }

        var before = request.StatusId;
        request.StatusId = StatusIds.PurchaseRequest.Cancelled;
        request.CancelReason = reason;
        request.CancelledAt = timeProvider.GetUtcNow();
        await staffing.ReleaseAsync(request, cancellationToken);
        await harvestPlans.CancelPlanAsync(request, reason, cancellationToken);
        await orderFromRequest.CancelDraftAsync(request, actorAccountId, reason, cancellationToken);
        audit.Record(new AuditEntry("PurchaseRequest.Cancelled", PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            ActorAccountId = actorAccountId,
            Before = new { Status = statusCatalog.CodeOf(before) },
            After = new { Status = statusCatalog.CodeOf(request.StatusId) },
            Reason = reason,
        });
        await notifications.CancelledAsync(request, cancellationToken);
        return await PurchaseRequestRules.SaveAsync(unitOfWork, request, PurchaseRequestRules.AllowsCancel, r => Task.FromResult(statusCatalog.DisplayNameOf(r.StatusId)), cancellationToken);
    }

    /// <summary>
    /// The trader agrees to the Owner's proposal (owner decisions of 29/11/2026): the proposed cages, price per kg and pickup date become the terms of the request,
    /// which waits for the Owner's answer again, and the Draft order it made takes them. The Owners are told.
    /// </summary>
    public async Task<Result<TraderPurchaseRequestView>> AgreeAsync(Guid accountId, Guid requestId, AnswerPurchaseRequestProposal entry, CancellationToken cancellationToken)
    {
        var (request, refused) = await LoadProposalAsync(accountId, requestId, entry.RowVersion, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var before = new { Status = statusCatalog.CodeOf(StatusIds.PurchaseRequest.AwaitingTraderAgreement), request!.RequestedCages, request.PricePerKg, request.PickupDate };
        request.StatusId = StatusIds.PurchaseRequest.AwaitingResponse;
        request.ProposalAgreedAt = timeProvider.GetUtcNow();
        PurchaseRequestRules.TakeAgreedProposal(request);
        await orderFromRequest.UpdateDraftTermsAsync(request, accountId, "The trader agreed to the proposed terms of the purchase request.", cancellationToken);
        audit.Record(new AuditEntry("PurchaseRequest.ProposalAgreed", PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            ActorAccountId = accountId,
            Before = before,
            After = new { Status = statusCatalog.CodeOf(request.StatusId), request.RequestedCages, request.PricePerKg, request.PickupDate },
        });
        await notifications.ProposalAnsweredAsync(request, agreed: true, cancellationToken);
        return await SaveAnswerAsync(request, cancellationToken);
    }

    /// <summary>
    /// The trader answers the Owner's proposal with other terms (owner decisions of 29/11/2026): whole cages, a price per kg and a pickup date not before today nor before
    /// the work day the harvest is planned on, at least one of them other than the proposal. They replace the terms of the request, the proposal is cleared, the request waits
    /// for the Owner again (who accepts, proposes again or declines), and the Draft order takes them. The Owners are told (MSG-SALE-30).
    /// </summary>
    public async Task<Result<TraderPurchaseRequestView>> CounterAsync(Guid accountId, Guid requestId, CounterPurchaseRequestProposal entry, CancellationToken cancellationToken)
    {
        var (request, refused) = await LoadProposalAsync(accountId, requestId, entry.RowVersion, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var note = PurchaseRequestRules.CleanText(entry.Note);
        var plannedOn = await harvestPlans.PlannedWorkDateAsync(request!, cancellationToken);
        var invalid = new List<string>();
        if (!PurchaseRequestRules.IsCages(entry.Cages))
        {
            invalid.Add("Requested cages");
        }

        if (!PurchaseRequestRules.IsPricePerKg(entry.PricePerKg))
        {
            invalid.Add(PriceField);
        }

        if (entry.PickupDate is not { } pickupDate || pickupDate < timeProvider.Today() || pickupDate < plannedOn)
        {
            invalid.Add("Pickup date");
        }

        if (note?.Length > PurchaseRequestRules.MaxTextLength)
        {
            invalid.Add("Note");
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        if (entry.Cages == request!.ProposedCages && entry.PricePerKg == request.ProposedPricePerKg && entry.PickupDate == request.ProposedPickupDate)
        {
            return AppError.Invalid("Counter", "These are the proposed terms: agree to them instead.");
        }

        var before = new
        {
            Status = statusCatalog.CodeOf(request.StatusId), request.RequestedCages, request.PricePerKg, request.PickupDate,
            ProposedCages = request.ProposedCages, ProposedPricePerKg = request.ProposedPricePerKg, ProposedPickupDate = request.ProposedPickupDate,
        };
        request.RequestedCages = entry.Cages!.Value;
        request.PricePerKg = entry.PricePerKg;
        request.PickupDate = entry.PickupDate!.Value;
        request.CounterNote = note;
        request.CounteredAt = timeProvider.GetUtcNow();
        request.ProposedCages = null;
        request.ProposedPricePerKg = null;
        request.ProposedPickupDate = null;
        request.ProposalNote = null;
        request.ProposedAt = null;
        request.ProposedByAccountId = null;
        request.ProposalAgreedAt = null;
        request.StatusId = StatusIds.PurchaseRequest.AwaitingResponse;
        await orderFromRequest.UpdateDraftTermsAsync(request, accountId, "The trader sent other terms for the purchase request.", cancellationToken);
        audit.Record(new AuditEntry("PurchaseRequest.Countered", PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            ActorAccountId = accountId,
            Before = before,
            After = new { Status = statusCatalog.CodeOf(request.StatusId), request.RequestedCages, request.PricePerKg, request.PickupDate, Note = note },
        });
        await notifications.CounteredAsync(request, cancellationToken);
        return await SaveAnswerAsync(request, cancellationToken);
    }

    /// <summary>
    /// The trader refuses the Owner's proposal (owner decision of 29/11/2026): the request is cancelled with the reason, or a default one, and
    /// the Draft order it made with it. The Owners are told; the trader sends a new request to buy on other terms.
    /// </summary>
    public Task<Result<TraderPurchaseRequestView>> RefuseAsync(Guid accountId, Guid requestId, AnswerPurchaseRequestProposal entry, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => RefuseCoreAsync(accountId, requestId, entry, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<TraderPurchaseRequestView>> RefuseCoreAsync(Guid accountId, Guid requestId, AnswerPurchaseRequestProposal entry, CancellationToken cancellationToken)
    {
        var (request, refused) = await LoadProposalAsync(accountId, requestId, entry.RowVersion, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var reason = PurchaseRequestRules.CleanText(entry.Reason);
        if (reason?.Length > PurchaseRequestRules.MaxTextLength)
        {
            return AppError.Invalid("Reason");
        }

        request!.StatusId = StatusIds.PurchaseRequest.Cancelled;
        request.CancelReason = reason ?? ProposalRefusedReason;
        request.CancelledAt = timeProvider.GetUtcNow();
        await staffing.ReleaseAsync(request, cancellationToken);
        await harvestPlans.CancelPlanAsync(request, request.CancelReason, cancellationToken);
        await orderFromRequest.CancelDraftAsync(request, accountId, request.CancelReason, cancellationToken);
        audit.Record(new AuditEntry("PurchaseRequest.ProposalRefused", PurchaseRequestRules.RecordType)
        {
            RecordId = request.Id,
            RecordCode = request.Code,
            ActorAccountId = accountId,
            Before = new { Status = statusCatalog.CodeOf(StatusIds.PurchaseRequest.AwaitingTraderAgreement) },
            After = new { Status = statusCatalog.CodeOf(request.StatusId) },
            Reason = request.CancelReason,
        });
        await notifications.ProposalAnsweredAsync(request, agreed: false, cancellationToken);
        return await SaveAnswerAsync(request, cancellationToken);
    }

    /// <summary>The reason kept on a request cancelled because its trader refused the proposal without giving one.</summary>
    public const string ProposalRefusedReason = "The trader did not agree to the proposed terms.";

    /// <summary>The field the trader's price per kg is named by.</summary>
    public const string PriceField = "Price per kg";

    // The status comes first, as in SALE-02: a proposal already answered or a request declined answers its status, not a stale form.
    private async Task<(PurchaseRequest? Request, AppError? Refused)> LoadProposalAsync(Guid accountId, Guid requestId, string? rowVersion, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(requestId, cancellationToken);
        if (request is null || request.Customer.AccountId != accountId)
        {
            return (null, AppError.NotFound);
        }

        if (!PurchaseRequestRules.AllowsProposalAnswer(request.StatusId))
        {
            return (null, PurchaseRequestRules.WrongStatus(statusCatalog.DisplayNameOf(request.StatusId)));
        }

        return await rowVersions.CheckAsync(request, rowVersion, cancellationToken) is { } conflict ? (null, conflict) : (request, null);
    }

    private async Task<Result<TraderPurchaseRequestView>> SaveAnswerAsync(PurchaseRequest request, CancellationToken cancellationToken)
    {
        if (await PurchaseRequestRules.SaveAsync(unitOfWork, request, PurchaseRequestRules.AllowsProposalAnswer, r => Task.FromResult(statusCatalog.DisplayNameOf(r.StatusId)), cancellationToken) is { } lost)
        {
            return lost;
        }

        return (await views.ForTraderAsync([request], cancellationToken))[0];
    }

    private async Task<PurchaseRequestSaved> SavedAsync(PurchaseRequest request, bool replayed, CancellationToken cancellationToken)
    {
        var saved = UserMessages.Saved(PurchaseRequestRules.ObjectName);
        return new PurchaseRequestSaved((await views.ForTraderAsync([request], cancellationToken))[0], saved.Text, saved.Code, replayed);
    }
}
