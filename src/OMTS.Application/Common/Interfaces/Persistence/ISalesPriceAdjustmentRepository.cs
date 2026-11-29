using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Common.Interfaces.Persistence;

public interface ISalesPriceAdjustmentRepository
{
    void Add(SalesPriceAdjustment adjustment);

    /// <summary>The adjustment, tracked, with its claim, its invoice (profile, price cuts) and the profile: what the cancellation changes.</summary>
    Task<SalesPriceAdjustment?> GetForEditAsync(Guid adjustmentId, CancellationToken cancellationToken);

    /// <summary>The adjustment with its claim, profile and invoice (zone, order), read only.</summary>
    Task<SalesPriceAdjustment?> GetDetailAsync(Guid adjustmentId, CancellationToken cancellationToken);
}
