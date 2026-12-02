using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>
/// The cages the order of a harvest plan asks for, which the plan is harvested against ("Đã thu 8/10 lồng"): the cages agreed on the trader's request when the order comes from one, else the cages of its lines as the
/// form of a plan works them out (<see cref="HarvestPlanReadService.CagesOf"/>).
/// </summary>
public sealed class HarvestPlanCageTargets(IHarvestPlanRepository plans, IProductRepository products)
{
    /// <summary>The cages ordered of each plan; a plan whose order does not say it in cages (a product with no Lồng unit) has no entry.</summary>
    public async Task<IReadOnlyDictionary<Guid, decimal>> OfAsync(IReadOnlyCollection<HarvestPlan> of, CancellationToken cancellationToken)
    {
        var orders = (await plans.OrdersWithLinesAsync(of.SelectMany(p => p.Orders).Select(o => o.OrderId).Distinct().ToList(), cancellationToken)).ToDictionary(o => o.Id);
        var productIds = orders.Values.Where(o => o.PurchaseRequest is null).SelectMany(o => o.Lines).Select(l => l.ProductId).Distinct().ToList();
        var catalogue = productIds.Count == 0 ? [] : (await products.GetByIdsAsync(productIds, cancellationToken)).ToDictionary(p => p.Id);
        var targets = new Dictionary<Guid, decimal>();
        foreach (var plan in of)
        {
            var cages = plan.Orders.Select(o => orders.TryGetValue(o.OrderId, out var order) ? CagesOf(order, catalogue) : null).ToList();
            if (cages.Count > 0 && cages.All(c => c is not null))
            {
                targets[plan.Id] = cages.Sum(c => c!.Value);
            }
        }

        return targets;
    }

    public async Task<decimal?> OfAsync(HarvestPlan plan, CancellationToken cancellationToken) =>
        (await OfAsync([plan], cancellationToken)).TryGetValue(plan.Id, out var cages) ? cages : null;

    /// <summary>The cages of the lots recorded from the plan.</summary>
    public static decimal Harvested(HarvestPlan plan) => plan.Lines.Sum(l => l.Lot?.CageCount ?? 0m);

    internal static decimal? CagesOf(SalesOrder order, IReadOnlyDictionary<Guid, Product> catalogue)
    {
        if (order.PurchaseRequest is { } request)
        {
            return request.AcceptedCages ?? PurchaseRequestRules.AgreedCages(request);
        }

        var lines = order.Lines.Select(l => HarvestPlanReadService.CagesOf(l, catalogue.GetValueOrDefault(l.ProductId))).ToList();
        return lines.Count > 0 && lines.All(c => c is not null) ? lines.Sum(c => c!.Value) : null;
    }
}
