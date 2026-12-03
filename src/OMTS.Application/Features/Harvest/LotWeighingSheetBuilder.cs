using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>What the caller may do on the sheets of a lot: weigh it (HarvestLots Edit in its zone) and whether they are the Cooperative Owner.</summary>
public readonly record struct SheetCaller(bool MayWeigh, bool IsOwner);

/// <summary>
/// The weighing sheets of a lot as the cooperative and the trader of each sheet see them (owner decisions of 24/11/2026 and 03/12/2026): one sheet with the cooperative's cages, the official weighing, beside the trader's
/// own cages, compared cage number by cage number, and the trader's agreement; and the list of every sheet of the lot with the lot's counts. The lot must be read with its product lines and its sheets with their cages,
/// the trader's cages, the reports, the order, its customer and its purchase request.
/// </summary>
public sealed class LotWeighingSheetBuilder(IHarvestLotRepository lots, IStatusCatalog statusCatalog, IAccountRepository accounts)
{
    /// <param name="caller">What the caller may do; on the trader's sheet only <see cref="SheetCaller.MayWeigh"/> is read.</param>
    /// <param name="traderView">The sheet is for the trader of the sheet, who may agree to the weighing.</param>
    public async Task<WeighingSheetView> BuildAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, SheetCaller caller, bool traderView, CancellationToken cancellationToken)
    {
        var invoiced = (await lots.InvoicedSheetIdsAsync([sheet.Id], cancellationToken)).Contains(sheet.Id);
        return Build(lot, sheet, caller, traderView, invoiced, (await WeighersAsync([sheet], cancellationToken)).GetValueOrDefault(sheet.Id));
    }

    /// <param name="weighedByName">The display name of the account that completed the sheet last; null when it was never completed.</param>
    public WeighingSheetView Build(HarvestLot lot, HarvestLotWeighingSheet sheet, SheetCaller caller, bool traderView, bool invoiced, string? weighedByName)
    {
        var cages = sheet.Cages.OrderBy(c => c.Number).ToList();
        var traderAccount = SheetOrderFacts.TraderAccountOf(sheet);
        var traderCages = traderAccount is null ? [] : sheet.TraderCages.OrderBy(c => c.Number).ToList();
        var products = lot.ProductLines.OrderBy(l => l.LineNumber).Select(line =>
        {
            var mine = cages.Where(c => c.ProductId == line.ProductId).ToList();
            var weighed = lot.ProductLines.Count == 1 ? sheet.WeighedKg : line.WeighedKg;
            return new LotCageProductTotal(
                line.LineNumber, line.ProductId, line.Product?.Code ?? string.Empty, line.Product?.Name ?? string.Empty, line.CageCount, mine.Count,
                SheetWeighingMatch.HidesCooperativeKg(sheet) && traderView ? null : mine.Sum(c => c.Kg), SheetWeighingMatch.HidesCooperativeKg(sheet) && traderView ? null : weighed);
        }).ToList();

        var open = lot.StatusId != StatusIds.HarvestLot.Closed;
        var needsCompleting = NeedsCompleting(lot, sheet);
        var agreed = traderAccount is not null && sheet.IsWeighingAgreed;
        var closed = sheet.IsWeighingClosed;
        var hidden = traderView && SheetWeighingMatch.HidesCooperativeKg(sheet);
        IReadOnlyList<int> mismatched = traderAccount is null ? [] : hidden ? SheetWeighingMatch.NotEntered(sheet) : SheetWeighingMatch.Mismatched(sheet);
        var awaitingRequest = SheetOrderFacts.UnacceptedRequestCodeOf(sheet);
        var stage = traderAccount is null ? (LotWeighingStage?)null : LotWeighingRounds.Stage(lot, sheet);
        IReadOnlyList<HarvestLotCageDispute> latest = traderAccount is null ? [] : LotWeighingRounds.Latest(sheet);
        var sent = open && !invoiced && !closed && sheet.WeighedKg is not null && !needsCompleting;
        var canAgree = traderView && sent && !agreed && !hidden && mismatched.Count == 0;
        // The Owner's buttons: a sheet with no trader has no closing.
        var owners = !traderView && caller.IsOwner && traderAccount is not null;
        var customer = sheet.SalesOrder?.Customer;
        var completed = sheet.WeighedKg is not null;
        var canEdit = (traderView || caller.MayWeigh) && open && !invoiced && !closed && (traderView || awaitingRequest is null);
        return new WeighingSheetView(
            sheet.Id, sheet.Number, sheet.Code, sheet.SalesOrderId, sheet.SalesOrder?.Code, customer?.Code, customer?.Name, invoiced, completed,
            !traderView && caller.IsOwner && open && !invoiced && !closed,
            !traderView && open && !invoiced && !closed && lot.Sheets.Count > 1 && (caller.IsOwner || (caller.MayWeigh && !completed)),
            lot.Id, lot.LotCode, lot.StatusId, statusCatalog.DisplayNameOf(lot.StatusId), RowVersionGuard.Encode(sheet.RowVersion), lot.CageCount, lot.EstimatedKg,
            [.. cages.Select(c => new LotCageView(c.Id, c.Number, c.ProductId, hidden ? null : c.Kg, c.WeighedAt))],
            products, hidden ? null : cages.Sum(c => c.Kg), hidden ? null : sheet.WeighedKg, sheet.WeighedAt, needsCompleting, canEdit,
            sheet.SalesOrder is null ? [] : [sheet.SalesOrder.Code], SheetOrderFacts.TraderNameOf(sheet),
            [.. traderCages.Select(c => new LotTraderCageView(c.Id, c.Number, c.Kg, c.WeighedAt))], traderCages.Sum(c => c.Kg),
            agreed ? new LotWeighingAgreement(sheet.WeighingAgreedAt!.Value, sheet.WeighingAgreedKg!.Value) : null,
            traderAccount is not null && !agreed && !closed,
            canAgree,
            LotCageCount.Harvested(lot),
            awaitingRequest,
            stage,
            latest.Count == 0 ? null : latest[0].Round,
            [.. latest.Select(d => View(d, hidden))],
            traderView && sent && !agreed && !hidden && stage == LotWeighingStage.AwaitingTrader,
            SheetOrderFacts.OrderedKgOf(lot, sheet),
            weighedByName,
            hidden,
            mismatched,
            closed ? new WeighingSheetClosure(sheet.WeighingClosedAt!.Value, sheet.WeighingCloseReason) : null,
            owners && sent && agreed && mismatched.Count == 0,
            owners && sent,
            owners && open && !invoiced && closed);
    }

    /// <summary>The lot with its sheets: the counts of the lot over every sheet and one row per sheet, by number.</summary>
    public async Task<LotWeighingSummary> SummaryAsync(HarvestLot lot, SheetCaller caller, CancellationToken cancellationToken)
    {
        var invoiced = await lots.InvoicedSheetIdsAsync([.. lot.Sheets.Select(s => s.Id)], cancellationToken);
        var open = lot.StatusId != StatusIds.HarvestLot.Closed;
        var weighers = await WeighersAsync(lot.Sheets, cancellationToken);
        var rows = lot.Sheets.OrderBy(s => s.Number).Select(sheet =>
        {
            var traderAccount = SheetOrderFacts.TraderAccountOf(sheet);
            var agreed = traderAccount is not null && sheet.IsWeighingAgreed;
            var customer = sheet.SalesOrder?.Customer;
            return new WeighingSheetRow(
                sheet.Id, sheet.Number, sheet.Code, sheet.SalesOrderId, sheet.SalesOrder?.Code, customer?.Code, customer?.Name, sheet.Cages.Count, sheet.Cages.Sum(c => c.Kg), sheet.TraderCages.Count,
                sheet.WeighedKg, sheet.WeighedAt, NeedsCompleting(lot, sheet), sheet.WeighedKg is not null, agreed, traderAccount is not null && !agreed && !sheet.IsWeighingClosed, invoiced.Contains(sheet.Id),
                traderAccount is null ? null : LotWeighingRounds.Stage(lot, sheet), RowVersionGuard.Encode(sheet.RowVersion),
                SheetOrderFacts.OrderedKgOf(lot, sheet), weighers.GetValueOrDefault(sheet.Id), sheet.IsWeighingClosed);
        }).ToList();
        return new LotWeighingSummary(
            lot.Id, lot.LotCode, lot.StatusId, statusCatalog.DisplayNameOf(lot.StatusId), LotCageCount.Harvested(lot), LotCageCount.Weighed(lot), LotCageCount.Difference(lot),
            rows.Sum(r => r.CagesKg), lot.WeighedKg, caller.IsOwner && open, caller.MayWeigh && open, rows);
    }

    /// <summary>The display name of the account that completed each sheet last, by sheet id; one read for all the sheets, none for a sheet never completed.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> WeighersAsync(IEnumerable<HarvestLotWeighingSheet> sheets, CancellationToken cancellationToken)
    {
        var byId = sheets.Where(s => s.WeighedByAccountId is not null).ToList();
        if (byId.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var names = await accounts.GetDisplayNamesAsync([.. byId.Select(s => s.WeighedByAccountId!.Value).Distinct()], cancellationToken);
        return byId.Where(s => names.ContainsKey(s.WeighedByAccountId!.Value)).ToDictionary(s => s.Id, s => names[s.WeighedByAccountId!.Value]);
    }

    private static LotCageDisputeView View(HarvestLotCageDispute d, bool hidden) =>
        new(d.Id, d.Round, d.CageNumber, hidden ? null : d.CooperativeKg, d.TraderKg, d.TraderNote, d.ReportedAt,
            d.Answer is { } kind ? new LotCageDisputeAnswerView(kind, hidden ? null : d.AnswerKg ?? d.CooperativeKg, d.AnswerNote, d.AnsweredAt ?? d.ReportedAt) : null);

    /// <summary>The sheet's cages differ from its last completed weighing; a sheet with no cage (not started, or weighed before cages) has nothing to complete.</summary>
    internal static bool NeedsCompleting(HarvestLot lot, HarvestLotWeighingSheet sheet)
    {
        var cages = sheet.Cages;
        if (cages.Count == 0)
        {
            return false;
        }

        if (sheet.WeighedKg is null)
        {
            return true;
        }

        if (lot.ProductLines.Count == 0)
        {
            return cages.Sum(c => c.Kg) != sheet.WeighedKg;
        }

        var products = lot.ProductLines.Select(l => l.ProductId).ToHashSet();
        return cages.Any(c => c.ProductId is not { } id || !products.Contains(id))
            || lot.ProductLines.Any(l => cages.Where(c => c.ProductId == l.ProductId).Sum(c => c.Kg) != (lot.ProductLines.Count == 1 ? sheet.WeighedKg : l.WeighedKg));
    }
}
