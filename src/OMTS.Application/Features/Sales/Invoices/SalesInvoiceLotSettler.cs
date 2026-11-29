using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Invoices;

/// <summary>
/// A lot that an invoice leaves with no kg is sold out and closes by itself (owner decision of 29/11/2026), in the caller's unit of work: the reason is Sold whole lot, the close date is the date of the
/// invoice, the actor of the audit row is the author of the invoice, and the LotClose rows of the product ledger are written by the same close. When an edit gives the kg back to a lot this invoice closed
/// without the "sold the whole lot" tick, the lot is reopened with the cause <see cref="HarvestLotReopenCause.SalesInvoiceEdited"/>. A lot closed by hand or by another invoice is never touched. The kg left
/// are worked out from the figures of the database with this invoice's kg swapped for the kg it will hold once saved, so call this after the invoice lines are changed and before the save.
/// </summary>
public sealed class SalesInvoiceLotSettler(IHarvestLotRepository lots, IHarvestLotSalesQuery sales, HarvestLotStatusService statuses, TimeProvider timeProvider)
{
    /// <param name="invoice">The invoice as it will be saved, with its lines.</param>
    /// <param name="kgBefore">The kg of each lot the invoice held in the database; empty for a new invoice.</param>
    internal async Task SettleAsync(SalesInvoice invoice, IReadOnlyDictionary<Guid, decimal> kgBefore, CancellationToken cancellationToken)
    {
        var kgAfter = invoice.Lines.GroupBy(l => l.HarvestLotId).ToDictionary(g => g.Key, g => g.Sum(l => l.Kg));
        var lotIds = kgAfter.Keys.Union(kgBefore.Keys).ToList();
        if (lotIds.Count == 0)
        {
            return;
        }

        var figures = await sales.FiguresAsync(lotIds, cancellationToken);
        var today = timeProvider.Today();
        foreach (var lot in await lots.ListForInvoiceAsync(lotIds, cancellationToken))
        {
            var current = figures.GetValueOrDefault(lot.Id, LotSalesFigures.None);
            var after = current with { InvoicedKg = current.InvoicedKg - kgBefore.GetValueOrDefault(lot.Id) + kgAfter.GetValueOrDefault(lot.Id) };
            var soldOut = lot.WeighedKg is not null && HarvestLotFigures.Of(lot, after).RemainingKg <= 0m;
            if (lot.IsForSale && soldOut)
            {
                if (await statuses.CloseSoldWholeLotAsync(lot, invoice.InvoiceDate, invoice.Id, cancellationToken, invoice.CreatedByAccountId) is { } refused)
                {
                    throw new InvalidOperationException($"Harvest lot {lot.LotCode} was checked for sale and cannot be closed by invoice {invoice.Code}: {refused.Message.Text}");
                }
            }
            else if (!soldOut && lot.StatusId == StatusIds.HarvestLot.Closed && lot.ClosedBySalesInvoiceId == invoice.Id && !invoice.Lines.Any(l => l.HarvestLotId == lot.Id && l.SoldWholeLot))
            {
                await statuses.ReopenAsync(lot, today, HarvestLotReopenCause.SalesInvoiceEdited, invoice.Id, cancellationToken: cancellationToken);
            }
        }
    }
}
