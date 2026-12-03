using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Invoices;

/// <summary>What an invoice save does to the status of one of its lots.</summary>
internal enum LotSettlement
{
    None,
    Close,
    Reopen,
}

/// <summary>
/// The status of a lot follows its kg only (owner decisions of 29/11 and 02/12/2026), in the caller's unit of work. A lot an invoice leaves with no kg is sold out and closes by itself: the reason is Sold
/// whole lot, the close date is the date of the invoice, the actor of the audit row is the author of the invoice, and the LotClose rows of the product ledger are written by the same close. When an edit gives
/// kg back to a lot this invoice closed (fewer kg on it than before), the lot is reopened with the cause <see cref="HarvestLotReopenCause.SalesInvoiceEdited"/>, also when the old "sold the whole lot" tick closed it. A lot closed by hand,
/// by the time limit or by another invoice is never touched. Each line's "sold the whole lot" mark is set to whether its lot is sold out once saved. The kg left are worked out from the figures of the
/// database with this invoice's kg swapped for the kg it will hold once saved, so call this after the invoice lines are changed and before the save.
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
            foreach (var line in invoice.Lines.Where(l => l.HarvestLotId == lot.Id))
            {
                line.SoldWholeLot = soldOut;
            }

            var givesKgBack = kgAfter.GetValueOrDefault(lot.Id) < kgBefore.GetValueOrDefault(lot.Id);
            switch (Decide(lot, invoice.Id, soldOut, givesKgBack))
            {
                case LotSettlement.Close:
                    if (await statuses.CloseSoldWholeLotAsync(lot, invoice.InvoiceDate, invoice.Id, cancellationToken, invoice.CreatedByAccountId) is { } refused)
                    {
                        throw new InvalidOperationException($"Harvest lot {lot.LotCode} was checked for sale and cannot be closed by invoice {invoice.Code}: {refused.Message.Text}");
                    }

                    break;
                case LotSettlement.Reopen:
                    await statuses.ReopenAsync(lot, today, HarvestLotReopenCause.SalesInvoiceEdited, invoice.Id, cancellationToken: cancellationToken);
                    break;
            }
        }
    }

    /// <summary>
    /// Close a lot for sale that is sold out; reopen a lot this invoice closed when this save gives it kg back and it is no longer sold out; leave every other lot alone. A save that gives nothing back
    /// (a note, a price) never reopens a lot, also one the old tick closed with kg left.
    /// </summary>
    internal static LotSettlement Decide(HarvestLot lot, Guid invoiceId, bool soldOut, bool givesKgBack) =>
        lot.IsForSale && soldOut ? LotSettlement.Close
        : givesKgBack && !soldOut && lot.StatusId == StatusIds.HarvestLot.Closed && lot.ClosedBySalesInvoiceId == invoiceId ? LotSettlement.Reopen
        : LotSettlement.None;
}
