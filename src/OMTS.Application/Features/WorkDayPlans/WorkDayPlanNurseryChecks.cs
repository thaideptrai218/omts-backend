using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Cultivation.Seeding;
using OMTS.Application.Features.Purchasing;
using OMTS.Domain.Entities.Purchasing;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>What decides whether a nursery Start plan can take a quantity from a seed lot: the stock on hand and what the other open Start plans already expect from the lot.</summary>
internal readonly record struct SourceSeedLotFacts(decimal OnHand, decimal Reserved);

/// <summary>
/// The seed lot a nursery Start plan takes its seed from: the stock left minus what the other open Start plans expect from the same lot. 400 on <c>Source seed lot</c> when no such lot exists, else 409 with
/// <c>SEED_LOT_EMPTY</c> (nothing on hand) or <c>SEED_LOT_SHORT</c> (the quantity is 0 or less, or above what is left after the other plans).
/// </summary>
public sealed class WorkDayPlanNurseryChecks(SeedingSessionReader seedLots, ISeedLotRepository lots, ISeedLotUsageQuery usage, IWorkDayPlanRepository plans)
{
    /// <summary>The seed lot has nothing on hand.</summary>
    public const string SeedLotEmpty = "SEED_LOT_EMPTY";

    /// <summary>The expected quantity is not above 0, or is more than the lot has left after the other open Start plans.</summary>
    public const string SeedLotShort = "SEED_LOT_SHORT";

    public const string SourceSeedLotField = "Source seed lot";
    public const string NurseryActionField = "Nursery action";

    /// <summary>The verdict for a seed lot and the quantity a Start plan expects from it: null when the plan may take it, else the reason code and the sentence.</summary>
    internal static (string Code, string Text)? Verdict(string lotCode, string unit, SourceSeedLotFacts facts, decimal quantity)
    {
        if (facts.OnHand <= 0)
        {
            return (SeedLotEmpty, $"Lô giống {lotCode} đã hết hàng trong kho.");
        }

        if (quantity <= 0)
        {
            return (SeedLotShort, "Số lượng dự kiến phải lớn hơn 0.");
        }

        var available = Math.Max(0m, facts.OnHand - facts.Reserved);
        return quantity > available
            ? (SeedLotShort, $"Lô giống {lotCode} còn {facts.OnHand:0.###} {unit} trong kho, đã dành {facts.Reserved:0.###} cho các kế hoạch ươm khác nên chỉ còn {available:0.###}; không thể dự kiến {quantity:0.###}.")
            : null;
    }

    /// <summary>The stock on hand of the lot: received, less returns and everything consumed.</summary>
    internal async Task<decimal> OnHandAsync(PurchaseReceiptLine lot, CancellationToken cancellationToken)
    {
        var consumed = (await usage.SeededAsync([lot.Id], cancellationToken)).GetValueOrDefault(lot.Id);
        var returned = await lots.ReturnedAsync(lot.Id, cancellationToken);
        return (lot.Quantity ?? 0m) - returned - consumed;
    }

    /// <summary>
    /// The source seed lot of a Start plan, checked with <see cref="Verdict"/>. <paramref name="exceptPlanId"/> is the plan being changed: what it already reserves is not counted. The lot comes back tracked, for the plan to
    /// point at.
    /// </summary>
    public async Task<(PurchaseReceiptLine? Lot, AppError? Error)> SourceSeedLotAsync(Guid lotId, decimal quantity, Guid? exceptPlanId, CancellationToken cancellationToken)
    {
        var lot = await seedLots.LotAsync(lotId, null, cancellationToken);
        if (lot is null)
        {
            return (null, AppError.Invalid(SourceSeedLotField));
        }

        var facts = new SourceSeedLotFacts(
            await OnHandAsync(lot, cancellationToken), (await plans.ReservedBySeedLotAsync([lot.Id], exceptPlanId, cancellationToken)).GetValueOrDefault(lot.Id));
        return Verdict(SeedingValues.LotCode(lot), lot.Item?.Unit ?? lot.Unit, facts, quantity) is { } refused
            ? (null, WorkDayPlanStaffingService.Refused(refused.Text, refused.Code))
            : (lot, null);
    }

    /// <summary>The seed lots a nursery Start plan can take from: the lots with something on hand, newest first, each with what the other open Start plans reserve.</summary>
    public async Task<IReadOnlyList<WorkDayPlanSeedLotOption>> OptionsAsync(Guid? exceptPlanId, CancellationToken cancellationToken)
    {
        var offered = (await lots.ListOfferedAsync(Guid.Empty, cancellationToken))
            .Select(l => (Lot: l, OnHand: l.QuantityReceived - l.QuantityReturned - l.QuantityConsumed))
            .Where(x => x.OnHand > 0)
            .ToList();
        var reserved = await plans.ReservedBySeedLotAsync(offered.Select(x => x.Lot.LineId).ToList(), exceptPlanId, cancellationToken);
        return offered.Select(x =>
        {
            var held = reserved.GetValueOrDefault(x.Lot.LineId);
            return new WorkDayPlanSeedLotOption(
                x.Lot.LineId, DocumentCodes.SeedLotCode(x.Lot.ReceiptCode, x.Lot.LineNumber), x.Lot.ItemName, x.Lot.SupplierName, x.Lot.Unit, x.Lot.ProductId, x.Lot.ProductName,
                x.OnHand, held, Math.Max(0m, x.OnHand - held));
        }).ToList();
    }
}
