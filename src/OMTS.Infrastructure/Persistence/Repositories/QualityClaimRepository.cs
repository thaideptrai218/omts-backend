using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Infrastructure.Persistence.Repositories;

internal sealed class QualityClaimRepository(OmtsDbContext db) : IQualityClaimRepository
{
    public void Add(QualityClaim claim) => db.QualityClaims.Add(claim);

    public void AddRound(QualityClaimRound round) => db.QualityClaimRounds.Add(round);

    public Task<bool> HasAwaitingAsync(Guid invoiceId, CancellationToken cancellationToken) =>
        db.QualityClaims.AnyAsync(
            c => c.InvoiceId == invoiceId
                && (c.StatusId == StatusIds.QualityClaim.AwaitingResponse || c.StatusId == StatusIds.QualityClaim.OfferMade || c.StatusId == StatusIds.QualityClaim.PriceCutRequested),
            cancellationToken);

    public Task<QualityClaim?> GetAwaitingForUpdateAsync(Guid invoiceId, CancellationToken cancellationToken) =>
        db.QualityClaims.FirstOrDefaultAsync(c => c.InvoiceId == invoiceId && c.StatusId == StatusIds.QualityClaim.AwaitingResponse, cancellationToken);

    public Task<QualityClaim?> GetForEditAsync(Guid claimId, CancellationToken cancellationToken) =>
        db.QualityClaims.Include(c => c.Customer).Include(c => c.Invoice).Include(c => c.Rounds).FirstOrDefaultAsync(c => c.Id == claimId, cancellationToken);

    public Task<QualityClaim?> GetDetailAsync(Guid claimId, CancellationToken cancellationToken) =>
        Detail().FirstOrDefaultAsync(c => c.Id == claimId, cancellationToken);

    public async Task<IReadOnlyList<QualityClaim>> ListOfInvoiceAsync(Guid invoiceId, CancellationToken cancellationToken) =>
        await db.QualityClaims.AsNoTracking().Where(c => c.InvoiceId == invoiceId).OrderByDescending(c => c.SentAt).ThenBy(c => c.Id).ToListAsync(cancellationToken);

    public async Task<(IReadOnlyList<QualityClaim> Items, int Total)> SearchAsync(PermittedZones zones, int? statusId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.QualityClaims.AsNoTracking();
        if (!zones.AllZones)
        {
            var zoneIds = zones.ZoneIds.ToList();
            query = query.Where(c => zoneIds.Contains(c.Invoice.ZoneId));
        }

        if (statusId is not null)
        {
            query = query.Where(c => c.StatusId == statusId);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query.Include(c => c.Customer).Include(c => c.Invoice).ThenInclude(i => i.SalesOrder).Include(c => c.Photos)
            // What waits for the Owner first: a new claim, or a price cut the trader asked for.
            .OrderBy(c => c.StatusId == StatusIds.QualityClaim.AwaitingResponse || c.StatusId == StatusIds.QualityClaim.PriceCutRequested ? 0 : 1).ThenByDescending(c => c.SentAt).ThenBy(c => c.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<(IReadOnlyList<QualityClaim> Items, int Total)> ListOfCustomerAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.QualityClaims.AsNoTracking().Where(c => c.CustomerId == customerId);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Include(c => c.Invoice).ThenInclude(i => i.SalesOrder).Include(c => c.Photos)
            .OrderByDescending(c => c.SentAt).ThenBy(c => c.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<QualityClaimCounts> CountsAsync(PermittedZones zones, CancellationToken cancellationToken)
    {
        var query = db.QualityClaims.AsNoTracking();
        if (!zones.AllZones)
        {
            var zoneIds = zones.ZoneIds.ToList();
            query = query.Where(c => zoneIds.Contains(c.Invoice.ZoneId));
        }

        var byStatus = await query.GroupBy(c => c.StatusId).Select(g => new { StatusId = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.StatusId, g => g.Count, cancellationToken);
        int Of(int statusId) => byStatus.GetValueOrDefault(statusId);
        return new QualityClaimCounts(
            byStatus.Values.Sum(), Of(StatusIds.QualityClaim.AwaitingResponse), Of(StatusIds.QualityClaim.OfferMade), Of(StatusIds.QualityClaim.Accepted), Of(StatusIds.QualityClaim.Resolved),
            Of(StatusIds.QualityClaim.OfferDeclined), Of(StatusIds.QualityClaim.Rejected), Of(StatusIds.QualityClaim.PriceCutRequested));
    }

    public async Task<QualityClaimResolutionRow?> GetResolutionAsync(Guid claimId, CancellationToken cancellationToken)
    {
        var salesReturn = await db.SalesReturns.AsNoTracking().Where(r => r.QualityClaimId == claimId).Where(SalesReturn.Standing)
            .Select(r => new { r.Id, r.Code, r.Value, r.DebtPart, r.RefundPart, r.CreatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (salesReturn is not null)
        {
            var voucher = await db.CustomerPayments.AsNoTracking().Where(p => p.SalesReturnId == salesReturn.Id && p.StatusId != StatusIds.CustomerPayment.Cancelled)
                .Select(p => new { p.Id, p.Code }).FirstOrDefaultAsync(cancellationToken);
            return new QualityClaimResolutionRow("Return", salesReturn.Id, salesReturn.Code, salesReturn.Value, salesReturn.DebtPart, salesReturn.RefundPart, voucher?.Id, voucher?.Code, salesReturn.CreatedAt);
        }

        var adjustment = await db.SalesPriceAdjustments.AsNoTracking().Where(a => a.ClaimId == claimId).Where(SalesPriceAdjustment.Standing)
            .Select(a => new { a.Id, a.Code, a.Amount, a.DebtPart, a.RefundPart, a.CreatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (adjustment is null)
        {
            return null;
        }

        var refund = await db.CustomerPayments.AsNoTracking().Where(p => p.SalesPriceAdjustmentId == adjustment.Id && p.StatusId != StatusIds.CustomerPayment.Cancelled)
            .Select(p => new { p.Id, p.Code }).FirstOrDefaultAsync(cancellationToken);
        return new QualityClaimResolutionRow("PriceAdjustment", adjustment.Id, adjustment.Code, adjustment.Amount, adjustment.DebtPart, adjustment.RefundPart, refund?.Id, refund?.Code, adjustment.CreatedAt);
    }

    public async Task<IReadOnlyList<QualityClaimSending>> ListSendingsAsync(Guid claimId, CancellationToken cancellationToken) =>
        await db.Notifications.AsNoTracking()
            .Where(n => n.RelatedRecordType == RelatedRecordTypes.QualityClaim && n.RelatedRecordId == claimId && n.Channel != NotificationChannel.InApp)
            .OrderBy(n => n.CreatedAt)
            .Select(n => new QualityClaimSending(n.Channel, n.PhoneNumber, n.DeliveryStatusId, n.DeliveryStatusAt))
            .ToListAsync(cancellationToken);

    private IQueryable<QualityClaim> Detail() => db.QualityClaims.AsNoTracking().AsSplitQuery()
        .Include(c => c.Photos)
        .Include(c => c.Rounds)
        .Include(c => c.Customer)
        .Include(c => c.Invoice).ThenInclude(i => i.Zone)
        .Include(c => c.Invoice).ThenInclude(i => i.Lines).ThenInclude(l => l.Product)
        .Include(c => c.Invoice).ThenInclude(i => i.Lines).ThenInclude(l => l.HarvestLot).ThenInclude(l => l.Raft)
        .Include(c => c.Invoice).ThenInclude(i => i.SalesOrder)
        .Include(c => c.Invoice).ThenInclude(i => i.PriceCuts);
}
