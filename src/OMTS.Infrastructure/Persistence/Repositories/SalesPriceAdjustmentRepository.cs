using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Infrastructure.Persistence.Repositories;

internal sealed class SalesPriceAdjustmentRepository(OmtsDbContext db) : ISalesPriceAdjustmentRepository
{
    public void Add(SalesPriceAdjustment adjustment) => db.SalesPriceAdjustments.Add(adjustment);

    public Task<SalesPriceAdjustment?> GetForEditAsync(Guid adjustmentId, CancellationToken cancellationToken) =>
        db.SalesPriceAdjustments.AsSplitQuery()
            .Include(a => a.Claim)
            .Include(a => a.Customer)
            .Include(a => a.Invoice).ThenInclude(i => i.PriceCuts)
            .FirstOrDefaultAsync(a => a.Id == adjustmentId, cancellationToken);

    public Task<SalesPriceAdjustment?> GetDetailAsync(Guid adjustmentId, CancellationToken cancellationToken) =>
        db.SalesPriceAdjustments.AsNoTracking().AsSplitQuery()
            .Include(a => a.Claim)
            .Include(a => a.Customer)
            .Include(a => a.Invoice).ThenInclude(i => i.Zone)
            .Include(a => a.Invoice).ThenInclude(i => i.SalesOrder)
            .FirstOrDefaultAsync(a => a.Id == adjustmentId, cancellationToken);
}
