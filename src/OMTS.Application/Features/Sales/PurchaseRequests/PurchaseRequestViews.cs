using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Sales.Debts;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.Features.Sales.Requests;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales.PurchaseRequests;

/// <summary>
/// Builds the answers: Fulfilled is worked out once per list (BR-SALE-01), and only staff get the profile, the sendings and the
/// staffing plan.
/// </summary>
public sealed class PurchaseRequestViews(
    IPurchaseRequestRepository requests,
    IWorkDayPlanRepository workDayPlans,
    IPurchaseRequestFulfilment fulfilment,
    ISalesOrderRepository orders,
    CustomerDebtReader debts,
    IProductRepository products,
    ICooperativeRepository cooperatives,
    IStatusCatalog statusCatalog)
{
    public async Task<IReadOnlyList<PurchaseRequestView>> ForStaffAsync(IReadOnlyList<PurchaseRequest> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var fulfilled = await FulfilledAsync(rows, cancellationToken);
        var sendings = (await requests.ListSendingsAsync(ids, cancellationToken)).ToLookup(s => s.RequestId);
        var owed = await debts.DebtsAsync(rows.Select(r => r.CustomerId).ToList(), cancellationToken);
        var ordersOf = await OrdersOfAsync(rows, cancellationToken);
        var plansOf = (await workDayPlans.HarvestForPurchasesAsync(ids, cancellationToken)).ToDictionary(p => p.PurchaseRequestId!.Value);
        var estimate = await EstimatesAsync(rows, cancellationToken);
        return rows.Select(r =>
        {
            var isFulfilled = fulfilled.Contains(r.Id);
            var plan = plansOf.GetValueOrDefault(r.Id);
            return new PurchaseRequestView(
                r.Id,
                new PurchaseRequestCustomerView(r.CustomerId, r.Customer.Name, r.Customer.PhoneNumber, owed[r.CustomerId], r.Customer.Code),
                r.ProductId, r.Product.Name, r.RequestedCages, r.PickupDate, r.Note, r.SentAt,
                r.StatusId, StatusName(r, isFulfilled), isFulfilled, Response(r), r.CancelReason, r.CancelledAt,
                sendings[r.Id].Select(Sending).ToList(),
                RowVersionGuard.Encode(r.RowVersion), ordersOf.GetValueOrDefault(r.Id)?.Id, ordersOf.GetValueOrDefault(r.Id)?.Code,
                r.Code, PurchaseStaffingService.Summary(r), r.HarvestCompletedAt,
                r.PricePerKg, Proposal(r), PurchaseRequestRules.AgreedCages(r), PurchaseRequestRules.AgreedPricePerKg(r),
                r.PlacedByAccountId is not null, r.PlacedByAccountId is not null && PurchaseRequestRules.AllowsCancel(r.StatusId) && !isFulfilled,
                plan is null ? null : new PurchaseRequestWorkPlanView(plan.Id, plan.Code, plan.Status, plan.WorkDate, plan.RequiredPeople, WorkDayPlanRules.IsStaffed(plan.Status)),
                estimate(r), PurchaseRequestRules.AgreedPickup(r), Counter(r));
        }).ToList();
    }

    public async Task<IReadOnlyList<TraderPurchaseRequestView>> ForTraderAsync(IReadOnlyList<PurchaseRequest> rows, CancellationToken cancellationToken)
    {
        var fulfilled = await FulfilledAsync(rows, cancellationToken);
        var ordersOf = await OrdersOfAsync(rows, cancellationToken);
        var estimate = await EstimatesAsync(rows, cancellationToken);
        var plansOf = (await workDayPlans.HarvestForPurchasesAsync(rows.Select(r => r.Id).ToList(), cancellationToken)).ToDictionary(p => p.PurchaseRequestId!.Value);
        return rows.Select(r =>
        {
            var isFulfilled = fulfilled.Contains(r.Id);
            return new TraderPurchaseRequestView(
                r.Id, r.ProductId, r.Product.Name, r.RequestedCages, r.PickupDate, r.Note, r.SentAt,
                r.StatusId, StatusName(r, isFulfilled), isFulfilled, PurchaseRequestRules.AllowsCancel(r.StatusId) && !isFulfilled,
                Response(r), r.CancelReason, r.CancelledAt,
                RowVersionGuard.Encode(r.RowVersion),
                r.Code, r.HarvestCompletedAt, ordersOf.GetValueOrDefault(r.Id)?.Code,
                r.PricePerKg, Proposal(r), PurchaseRequestRules.AllowsProposalAnswer(r.StatusId),
                PurchaseRequestRules.AgreedCages(r), PurchaseRequestRules.AgreedPricePerKg(r), r.PlacedByAccountId is not null, estimate(r),
                PurchaseRequestRules.AgreedPickup(r), Counter(r), plansOf.GetValueOrDefault(r.Id)?.WorkDate);
        }).ToList();
    }

    /// <summary>The order of each request that has one (a request has at most one): the Draft order a Mini App request made, or the order the Owner made from it; one query for the whole list.</summary>
    private async Task<IReadOnlyDictionary<Guid, SalesOrder>> OrdersOfAsync(IReadOnlyList<PurchaseRequest> rows, CancellationToken cancellationToken)
    {
        var ordered = rows.Where(r => r.StatusId is StatusIds.PurchaseRequest.Ordered or StatusIds.PurchaseRequest.AwaitingResponse or StatusIds.PurchaseRequest.AwaitingStaff
            or StatusIds.PurchaseRequest.Accepted or StatusIds.PurchaseRequest.AwaitingTraderAgreement).Select(r => r.Id).ToList();
        return ordered.Count == 0
            ? new Dictionary<Guid, SalesOrder>()
            : (await orders.FindByPurchaseRequestsAsync(ordered, cancellationToken)).ToDictionary(o => o.PurchaseRequestId!.Value);
    }

    /// <summary>
    /// The estimate of each request (owner decision of 29/11/2026): the cages accepted, else agreed, times the estimated kg of a cage of its product, at the agreed price per kg.
    /// Null for a request whose product or cooperative is not found. One query for the products of the whole list.
    /// </summary>
    private async Task<Func<PurchaseRequest, PurchaseRequestEstimateView?>> EstimatesAsync(IReadOnlyList<PurchaseRequest> rows, CancellationToken cancellationToken)
    {
        var productsOf = (await products.GetByIdsAsync(rows.Select(r => r.ProductId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id);
        var average = (await cooperatives.GetCurrentAsync(cancellationToken))?.AverageKgPerCage;
        return r => average is { } kgPerCage && productsOf.GetValueOrDefault(r.ProductId) is { } product ? Estimate(r, product, kgPerCage) : null;
    }

    private static PurchaseRequestEstimateView Estimate(PurchaseRequest r, Product product, decimal averageKgPerCage)
    {
        var kg = SalesOrderRequestLine.EstimatedKg(product, r.AcceptedCages ?? PurchaseRequestRules.AgreedCages(r), averageKgPerCage);
        return new PurchaseRequestEstimateView(
            SalesOrderRequestLine.KgPerCage(product, averageKgPerCage), kg,
            PurchaseRequestRules.AgreedPricePerKg(r) is { } price ? decimal.Round(kg * price, 0, MidpointRounding.AwayFromZero) : null);
    }

    private async Task<IReadOnlySet<Guid>> FulfilledAsync(IReadOnlyList<PurchaseRequest> rows, CancellationToken cancellationToken) =>
        await fulfilment.FulfilledAmongAsync(rows.Where(r => r.StatusId == StatusIds.PurchaseRequest.Accepted).Select(r => r.Id).ToList(), cancellationToken);

    private string StatusName(PurchaseRequest r, bool fulfilled) => fulfilled ? PurchaseRequestRules.FulfilledStatus : statusCatalog.DisplayNameOf(r.StatusId);

    private static PurchaseRequestProposalView? Proposal(PurchaseRequest r) => r.ProposedAt is { } at
        ? new PurchaseRequestProposalView(r.ProposedCages!.Value, r.ProposedPricePerKg!.Value, r.ProposedPickupDate ?? r.PickupDate, r.ProposalNote, at, r.ProposalAgreedAt)
        : null;

    private static PurchaseRequestCounterView? Counter(PurchaseRequest r) => r.CounteredAt is { } at ? new PurchaseRequestCounterView(r.CounterNote, at) : null;

    private static PurchaseRequestResponseView? Response(PurchaseRequest r) =>
        r.RespondedAt is { } at ? new PurchaseRequestResponseView(r.AcceptedCages, r.AgreedPickupDate, r.PayLaterAgreed, r.ResponseNote, at) : null;

    private PurchaseRequestSendingView Sending(PurchaseRequestSending s) => new(
        s.Channel.ToString(), s.PhoneNumber, s.DeliveryStatusId, s.DeliveryStatusId is { } id ? statusCatalog.DisplayNameOf(id) : null, s.DeliveryStatusAt);
}
