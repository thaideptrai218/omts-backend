using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using OMTS.Infrastructure.Persistence.Configurations;

namespace OMTS.Infrastructure.Persistence.Queries;

/// <summary>SALE-09 on the indexes (InvoiceDate, ZoneId), lines by lot, payments by invoice and Notifications by related record: no index of its own and no query per invoice.</summary>
internal sealed class SalesInvoiceSearchReader(OmtsDbContext db) : ISalesInvoiceSearchReader
{
    public async Task<int> CountAsync(SalesInvoiceSearchFilter filter, CancellationToken cancellationToken) =>
        Filtered(filter) is { } query ? await query.CountAsync(cancellationToken) : 0;

    public async Task<IReadOnlyList<Guid>> CustomerIdsAsync(SalesInvoiceSearchFilter filter, CancellationToken cancellationToken) =>
        Filtered(filter) is { } query
            ? await query.Where(i => i.CustomerId != null).Select(i => i.CustomerId!.Value).Distinct().ToListAsync(cancellationToken)
            : [];

    public async Task<SalesInvoiceMatchPage> MatchAsync(SalesInvoiceSearchFilter filter, SalesInvoicePaidFilter? paid, int skip, int take, CancellationToken cancellationToken)
    {
        if (Filtered(filter) is not { } query)
        {
            return new SalesInvoiceMatchPage(0, 0m, []);
        }

        if (paid is { } state)
        {
            query = WithPaidState(query, state);
        }

        // One command for the count and the total of the Completed ones.
        var figures = await query
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Completed = g.Sum(i => i.StatusId == StatusIds.SalesInvoice.Completed ? i.Total : 0m) })
            .FirstOrDefaultAsync(cancellationToken);
        if (figures is null)
        {
            return new SalesInvoiceMatchPage(0, 0m, []);
        }

        var keys = await query
            .OrderByDescending(i => i.InvoicedAt).ThenByDescending(i => i.Code)
            .Skip(skip).Take(take)
            .Select(i => new SalesInvoiceSearchKey(
                i.Id,
                i.CustomerId,
                i.Total,
                i.StatusId,
                i.CustomerId != null
                    ? 0m
                    : i.Payments.Where(p => p.Kind == CustomerPaymentKind.Payment && p.StatusId != StatusIds.CustomerPayment.Cancelled && p.StatusId != StatusIds.CustomerPayment.PendingTransfer).Sum(p => (decimal?)p.Amount) ?? 0m))
            .ToListAsync(cancellationToken);
        // An invoice a sales return stands on was taken back whole (BR-CLAIM-03): its total is not part of the total of the invoices that stand.
        var takenBack = await query.Where(i => i.StatusId == StatusIds.SalesInvoice.Completed && i.Returns.Any(r => r.StatusId == StatusIds.SalesReturn.Recorded)).SumAsync(i => (decimal?)i.Total, cancellationToken) ?? 0m;
        return new SalesInvoiceMatchPage(figures.Count, figures.Completed - takenBack, keys);
    }

    /// <summary>
    /// The paid state of BR-SALE-08 in SQL: a walk-in invoice is paid when its own payments (not cancelled) cover its total, an invoice of a profile unless it is among the unpaid ones;
    /// a Cancelled invoice has no state.
    /// </summary>
    private static IQueryable<SalesInvoice> WithPaidState(IQueryable<SalesInvoice> query, SalesInvoicePaidFilter filter)
    {
        var unpaidIds = filter.UnpaidInvoiceIds.ToList();
        query = query.Where(i => i.StatusId != StatusIds.SalesInvoice.Cancelled);
        return filter.Paid
            ? query.Where(i => (i.CustomerId == null
                    && i.Total - (i.Payments.Where(p => p.Kind == CustomerPaymentKind.Payment && p.StatusId != StatusIds.CustomerPayment.Cancelled && p.StatusId != StatusIds.CustomerPayment.PendingTransfer).Sum(p => (decimal?)p.Amount) ?? 0m) <= 0m)
                || (i.CustomerId != null && !unpaidIds.Contains(i.Id)))
            : query.Where(i => (i.CustomerId == null
                    && i.Total - (i.Payments.Where(p => p.Kind == CustomerPaymentKind.Payment && p.StatusId != StatusIds.CustomerPayment.Cancelled && p.StatusId != StatusIds.CustomerPayment.PendingTransfer).Sum(p => (decimal?)p.Amount) ?? 0m) > 0m)
                || (i.CustomerId != null && unpaidIds.Contains(i.Id)));
    }

    /// <summary>The invoices of the filter; null when the filter cannot match anything.</summary>
    private IQueryable<SalesInvoice>? Filtered(SalesInvoiceSearchFilter filter)
    {
        var query = db.SalesInvoices.AsNoTracking().Where(i => i.InvoiceDate >= filter.From && i.InvoiceDate <= filter.To);
        if (filter.ZoneIds is { } zoneIds)
        {
            var ids = zoneIds.ToList();
            query = query.Where(i => ids.Contains(i.ZoneId));
        }

        if (filter.CustomerId is { } customerId)
        {
            query = query.Where(i => i.CustomerId == customerId);
        }

        if (filter.SalesOrderId is { } orderId)
        {
            query = query.Where(i => i.SalesOrderId == orderId);
        }

        if (filter.HarvestLotId is { } lotId)
        {
            query = query.Where(i => i.Lines.Any(l => l.HarvestLotId == lotId));
        }

        if (filter.RaftId is { } raftId)
        {
            query = query.Where(i => i.Lines.Any(l => l.HarvestLot.RaftId == raftId));
        }

        if (filter.StatusId is { } statusId)
        {
            query = query.Where(i => i.StatusId == statusId);
        }

        if (!string.IsNullOrWhiteSpace(filter.Code))
        {
            // A text longer than the column cannot match, and a very long parameter is not something to send to the database. Otherwise translated with the wildcards as plain text.
            var code = filter.Code.Trim();
            if (code.Length > Lengths.Code)
            {
                return null;
            }

            query = query.Where(i => i.Code.Contains(code));
        }

        if (!string.IsNullOrWhiteSpace(filter.OrderCode))
        {
            // Same rule as the invoice code, on the order the invoice was made from: an invoice without an order never matches.
            var orderCode = filter.OrderCode.Trim();
            if (orderCode.Length > Lengths.Code)
            {
                return null;
            }

            query = query.Where(i => i.SalesOrder != null && i.SalesOrder.Code.Contains(orderCode));
        }

        if (filter.CashCollectedBy is { } collector)
        {
            query = query.Where(i => i.Payments.Any(p => p.CollectedByAccountId == collector && p.Method == CustomerPaymentMethod.Cash && p.Kind == CustomerPaymentKind.Payment
                && p.StatusId == StatusIds.CustomerPayment.AwaitingConfirmation));
        }

        return query;
    }

    public async Task<IReadOnlyList<SalesInvoiceSearchRow>> RowsAsync(IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return [];
        }

        var ids = invoiceIds.ToList();
        return await db.SalesInvoices.AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .Select(i => new SalesInvoiceSearchRow(
                i.Id, i.Code, i.InvoicedAt, i.InvoiceDate, i.ZoneId, i.Zone.Code, i.Zone.Name,
                i.CustomerId, i.Customer == null ? null : i.Customer.Name, i.Customer == null ? null : i.Customer.PhoneNumber, i.Total, i.StatusId, i.PaymentTerm,
                i.Customer == null ? null : i.Customer.Code, i.SalesOrderId, i.SalesOrder == null ? null : i.SalesOrder.Code))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, SalesInvoiceLatestSending>> LatestSendingsAsync(IReadOnlyCollection<Guid> invoiceIds, CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return new Dictionary<Guid, SalesInvoiceLatestSending>();
        }

        // The invoice message only, as the detail reads it: the cancellation notice (SALE-08) is not a sending of the invoice.
        var ids = invoiceIds.ToList();
        var sendings = await db.Notifications.AsNoTracking()
            .Where(n => n.RelatedRecordType == RelatedRecordTypes.SalesInvoice && n.RelatedRecordId != null && ids.Contains(n.RelatedRecordId.Value)
                && n.Type == SalesInvoiceMessages.MessageType && n.Channel != NotificationChannel.InApp)
            .Select(n => new { InvoiceId = n.RelatedRecordId!.Value, n.DeliveryStatusId, n.DeliveryStatusAt, n.CreatedAt })
            .ToListAsync(cancellationToken);
        return sendings
            .GroupBy(s => s.InvoiceId)
            .ToDictionary(g => g.Key, g =>
            {
                var latest = g.MaxBy(s => s.CreatedAt)!;
                return new SalesInvoiceLatestSending(latest.DeliveryStatusId, latest.DeliveryStatusAt);
            });
    }

    public async Task<IReadOnlyDictionary<Guid, decimal>> CashAwaitingConfirmationAsync(
        IReadOnlyCollection<Guid> invoiceIds, Guid collectorAccountId, CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var ids = invoiceIds.ToList();
        return await db.CustomerPayments.AsNoTracking()
            .Where(p => p.InvoiceId != null && ids.Contains(p.InvoiceId.Value) && p.CollectedByAccountId == collectorAccountId && p.Method == CustomerPaymentMethod.Cash
                && p.Kind == CustomerPaymentKind.Payment && p.StatusId == StatusIds.CustomerPayment.AwaitingConfirmation)
            .GroupBy(p => p.InvoiceId!.Value)
            .Select(g => new { InvoiceId = g.Key, Amount = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
    }
}
