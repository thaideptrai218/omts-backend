using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.AccessManagement.Dtos;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The trader's side of the weighing at the port (owner decisions of 24/11/2026 and 03/12/2026): the trader of a sheet (the account of the customer of its order, <see cref="SheetOrderFacts"/>) weighs every cage beside
/// the cooperative on their own phone, and agrees to the weighing once the cooperative completed it and every cage matches (one scale at the port, so either side corrects what it typed wrong). The trader is not shown
/// the cooperative's kg before recording every cage the cooperative weighed. The Owner then closes the sheet (<see cref="HarvestSheetClosingService"/>), and only then is it invoiced; a lot of
/// several orders has a sheet for each trader, and each trader sees and weighs only their own. The id of a route is the id of a sheet, or the id of a lot that has a single sheet, which is the trader's (the routes of before
/// the sheets). The API checks that the caller is a trader; a sheet that is not theirs answers as not found (only the trader's own data). Instead of agreeing, the trader may report cages weighed wrong with their own kg
/// (owner decision of 02/12/2026); the cooperative answers them when it completes the sheet again (<see cref="HarvestLotWeighingService"/>). A sheet with an invoice no longer changes.
/// </summary>
public sealed class TraderWeighingService(
    IHarvestLotRepository lots,
    LotWeighingSheetBuilder sheets,
    HarvestWeighingNotifier notifier,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IStatusCatalog statusCatalog,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string KgField = "Kg";
    public const string CagesField = "Cages";

    /// <summary>The MSG-GEN-01 field of a reported cage that is not on the sheet (<see cref="LotWeighingRounds.MayReport"/>).</summary>
    public static string CageField(int number) => $"Cage {number}";

    private const int MaxPageSize = 100;

    /// <summary>Two cages weighed at the same time on one sheet take the same number; the loser reads the sheet again and takes the next one.</summary>
    private const int MaxNumberAttempts = 3;

    /// <summary>The trader's sheets, the latest harvest first, then by sheet number.</summary>
    public async Task<Paged<TraderWeighingRow>> PageAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        // The page number is capped so the offset cannot overflow.
        var (pageNumber, size) = (Math.Clamp(page, 1, int.MaxValue / MaxPageSize), Math.Clamp(pageSize, 1, MaxPageSize));
        var all = await lots.ListSheetsOfTraderAsync(Trader(), cancellationToken);
        var shown = all.Skip((pageNumber - 1) * size).Take(size).ToList();
        var invoiced = await lots.InvoicedSheetIdsAsync([.. shown.Select(s => s.Id)], cancellationToken);
        var items = shown.Select(sheet =>
        {
            var lot = sheet.Lot;
            var hidden = SheetWeighingMatch.HidesCooperativeKg(sheet);
            var agreed = sheet.IsWeighingAgreed || sheet.IsWeighingClosed;
            return new TraderWeighingRow(
                sheet.Id, sheet.Code, sheet.Number, lot.Id, lot.LotCode, lot.HarvestedAt, sheet.SalesOrder?.Code, sheet.SalesOrder?.Customer?.Name, sheet.SalesOrder is null ? [] : [sheet.SalesOrder.Code],
                lot.ProductLines.OrderBy(l => l.LineNumber).FirstOrDefault()?.Product?.Name, sheet.Cages.Count, hidden ? null : sheet.Cages.Sum(c => c.Kg), sheet.TraderCages.Count, sheet.TraderCages.Sum(c => c.Kg),
                hidden ? null : sheet.WeighedKg, sheet.WeighedAt, lot.StatusId, statusCatalog.DisplayNameOf(lot.StatusId), agreed, !agreed, invoiced.Contains(sheet.Id),
                LotWeighingRounds.Stage(lot, sheet), sheet.IsWeighingClosed);
        }).ToList();
        return new Paged<TraderWeighingRow>(items, pageNumber, size, all.Count);
    }

    public async Task<Result<WeighingSheetView>> SheetAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, forEdit: false, cancellationToken);
        return found is null ? AppError.NotFound : await SheetOfAsync(found.Value.Lot, found.Value.Sheet, cancellationToken);
    }

    /// <summary>Weighs one of the trader's cages: the number asked for or the lowest the trader has not taken on the sheet (<see cref="SheetCageNumbers"/>) and the kg. A <c>clientOperationId</c> already saved on the sheet answers the sheet as it is.</summary>
    public async Task<Result<WeighingSheetView>> AddCageAsync(Guid id, AddTraderCageRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            // The lock is the lot's, which the id of the sheet leads to.
            var found = await FindAsync(id, forEdit: false, cancellationToken);
            if (found is null)
            {
                return AppError.NotFound;
            }

            try
            {
                return await SheetWeighingMatch.AloneAsync(unitOfWork, found.Value.Lot.Id, () => AddCageCoreAsync(id, request, cancellationToken), cancellationToken);
            }
            catch (DuplicateRecordException) when (attempt < MaxNumberAttempts)
            {
                continue;
            }
            catch (DuplicateRecordException exception)
            {
                throw new ConcurrencyConflictException(exception);
            }
        }
    }

    private async Task<Result<WeighingSheetView>> AddCageCoreAsync(Guid id, AddTraderCageRequest request, CancellationToken cancellationToken)
    {
            var editable = await EditableAsync(id, cancellationToken);
            if (!editable.IsSuccess)
            {
                return editable.Error!;
            }

            var (lot, sheet) = editable.Value;
            if (request.ClientOperationId is { } operation && sheet.TraderCages.Any(c => c.ClientOperationId == operation))
            {
                return await SheetOfAsync(lot, sheet, cancellationToken);
            }

            var check = new FieldCheck();
            check.Check(InvoiceMoney.IsKg(request.Kg), KgField);
            if (!check.IsValid)
            {
                return check.ToError();
            }

            var number = SheetCageNumbers.Next(sheet.TraderCages.Select(c => c.Number), request.Number);
            if (!number.IsSuccess)
            {
                return number.Error!;
            }

            var cage = new HarvestLotTraderCage
            {
                LotId = lot.Id,
                SheetId = sheet.Id,
                Number = number.Value,
                Kg = request.Kg!.Value,
                WeighedAt = timeProvider.GetUtcNow(),
                WeighedByAccountId = Trader(),
                ClientOperationId = request.ClientOperationId,
            };
            sheet.TraderCages.Add(cage);
            lots.AddTraderCage(cage);
            HarvestLotSheetService.ClearAgreement(sheet);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return await SheetOfAsync(lot, sheet, cancellationToken);
    }

    /// <summary>Weighs one of the trader's cages again; it keeps its number.</summary>
    public Task<Result<WeighingSheetView>> UpdateCageAsync(Guid id, Guid cageId, UpdateTraderCageRequest request, CancellationToken cancellationToken) =>
        AloneAsync(id, () => UpdateCageCoreAsync(id, cageId, request, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> UpdateCageCoreAsync(Guid id, Guid cageId, UpdateTraderCageRequest request, CancellationToken cancellationToken)
    {
        var editable = await EditableAsync(id, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var (lot, sheet) = editable.Value;
        if (sheet.TraderCages.FirstOrDefault(c => c.Id == cageId) is not { } cage)
        {
            return AppError.NotFound;
        }

        if (!InvoiceMoney.IsKg(request.Kg))
        {
            return AppError.Invalid(KgField);
        }

        cage.Kg = request.Kg!.Value;
        cage.WeighedAt = timeProvider.GetUtcNow();
        cage.WeighedByAccountId = Trader();
        HarvestLotSheetService.ClearAgreement(sheet);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, sheet, cancellationToken);
    }

    /// <summary>Takes one of the trader's cages off the sheet; its number is free again.</summary>
    public Task<Result<WeighingSheetView>> RemoveCageAsync(Guid id, Guid cageId, CancellationToken cancellationToken) =>
        AloneAsync(id, () => RemoveCageCoreAsync(id, cageId, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> RemoveCageCoreAsync(Guid id, Guid cageId, CancellationToken cancellationToken)
    {
        var editable = await EditableAsync(id, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var (lot, sheet) = editable.Value;
        if (sheet.TraderCages.FirstOrDefault(c => c.Id == cageId) is not { } cage)
        {
            return AppError.NotFound;
        }

        sheet.TraderCages.Remove(cage);
        lots.RemoveTraderCage(cage);
        HarvestLotSheetService.ClearAgreement(sheet);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, sheet, cancellationToken);
    }

    /// <summary>
    /// The trader agrees to the cooperative's completed weighing of the sheet, at the cooperative's kg whatever the trader's own cages say. 409 MSG-GEN-09 while the weighing is not completed, a cage waits for
    /// completing again, or the lot is Closed; MSG06 when the weighing was completed again since the sheet was read. Agreeing again to the same weighing changes nothing.
    /// </summary>
    public Task<Result<WeighingSheetView>> AgreeAsync(Guid id, AgreeLotWeighingRequest request, CancellationToken cancellationToken) =>
        AloneAsync(id, () => AgreeCoreAsync(id, request, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> AgreeCoreAsync(Guid id, AgreeLotWeighingRequest request, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, forEdit: true, cancellationToken);
        if (found is null)
        {
            return AppError.NotFound;
        }

        var (lot, sheet) = found.Value;
        // Before the version: a retry after a lost answer finds the agreement saved, whose save moved the version.
        if (sheet.IsWeighingAgreed || sheet.IsWeighingClosed)
        {
            return await SheetOfAsync(lot, sheet, cancellationToken);
        }

        if (await rowVersions.CheckAsync(sheet, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (await ClosedOrInvoicedAsync(lot, sheet, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (sheet.WeighedKg is not { } weighedKg || sheet.WeighedAt is not { } weighedAt || LotWeighingSheetBuilder.NeedsCompleting(lot, sheet))
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Weighing of sheet {sheet.Code}", "not completed"));
        }

        if (SheetWeighingMatch.Mismatched(sheet) is { Count: > 0 } mismatched)
        {
            // A trader who has not finished is not told which cages differ in kg: that would give the cooperative's away.
            return SheetWeighingMatch.TraderFinished(sheet) ? SheetWeighingMatch.NotMatching(sheet, mismatched) : SheetWeighingMatch.NotFinished(sheet);
        }

        sheet.WeighingAgreedAt = timeProvider.GetUtcNow();
        sheet.WeighingAgreedByAccountId = Trader();
        sheet.WeighingAgreedKg = weighedKg;
        sheet.WeighingAgreedFor = weighedAt;
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.WeighingAgreed, lot, lot.Raft.ZoneId) with
        {
            After = new { Sheet = sheet.Code, sheet.WeighingAgreedKg, sheet.WeighingAgreedFor, TraderCages = sheet.TraderCages.Count, TraderCagesKg = sheet.TraderCages.Sum(c => c.Kg) },
        });
        unitOfWork.MarkChanged(sheet);
        await notifier.AgreedAsync(lot, sheet, lot.Raft.ZoneId, SheetOrderFacts.TraderNameOf(sheet) ?? string.Empty, weighedKg, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, sheet, cancellationToken);
    }

    /// <summary>
    /// The trader reports cages of the cooperative's completed weighing of the sheet as weighed wrong or left out, each with the kg the trader says it has and a note (owner decision of 02/12/2026): a new report
    /// (round, counted per sheet) that waits for the cooperative, who is told. 409 MSG-GEN-09 while the weighing is not completed, a cage waits for completing again, the trader already agreed to it or a report already
    /// waits, or the lot is Closed; MSG06 when the weighing was sent again since the sheet was read; MSG-GEN-01 on <c>Cages</c> (none, or a cage twice), <c>Cage {n}</c> (not a cage of the sheet),
    /// <c>Cage {n} kg</c> and <c>Cage {n} note</c> (over 500 characters).
    /// </summary>
    public Task<Result<WeighingSheetView>> DisputeAsync(Guid id, DisputeLotWeighingRequest request, CancellationToken cancellationToken) =>
        AloneAsync(id, () => DisputeCoreAsync(id, request, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> DisputeCoreAsync(Guid id, DisputeLotWeighingRequest request, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, forEdit: true, cancellationToken);
        if (found is null)
        {
            return AppError.NotFound;
        }

        var (lot, sheet) = found.Value;
        if (await rowVersions.CheckAsync(sheet, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (await ClosedOrInvoicedAsync(lot, sheet, cancellationToken) is { } refused)
        {
            return refused;
        }

        var cages = sheet.Cages.ToList();
        var stage = LotWeighingRounds.Stage(lot, sheet);
        if (stage != LotWeighingStage.AwaitingTrader)
        {
            var state = stage switch
            {
                LotWeighingStage.Agreed => "agreed by the trader",
                LotWeighingStage.AwaitingCooperative => "awaiting the cooperative's answer to the cages reported",
                _ => "not completed",
            };
            return AppError.Conflict(UserMessages.WrongStatus($"Weighing of sheet {sheet.Code}", state));
        }

        // A report names the cooperative's kg back to the trader, who is not shown them before finishing.
        if (!SheetWeighingMatch.TraderFinished(sheet))
        {
            return SheetWeighingMatch.NotFinished(sheet);
        }

        var entries = request.Cages ?? [];
        var check = new FieldCheck();
        check.Check(entries.Count > 0 && entries.All(e => e.Number is not null) && entries.Select(e => e.Number).Distinct().Count() == entries.Count, CagesField);
        var reported = new List<(int Number, decimal CooperativeKg, decimal Kg, string? Note)>();
        foreach (var entry in entries.Where(e => e.Number is not null))
        {
            var number = entry.Number!.Value;
            var note = LotWeighingRounds.Clean(entry.Note);
            check.Check(LotWeighingRounds.MayReport(sheet, number), CageField(number));
            check.Check(InvoiceMoney.IsKg(entry.Kg), $"Cage {number} kg");
            check.Check((note?.Length ?? 0) <= LotWeighingRounds.MaxNoteLength, $"Cage {number} note");
            if (entry.Kg is { } kg)
            {
                reported.Add((number, cages.FirstOrDefault(c => c.Number == number)?.Kg ?? 0m, kg, note));
            }
        }

        if (!check.IsValid)
        {
            return check.ToError();
        }

        var round = sheet.CageDisputes.Count == 0 ? 1 : sheet.CageDisputes.Max(d => d.Round) + 1;
        var now = timeProvider.GetUtcNow();
        foreach (var (number, cooperativeKg, kg, note) in reported.OrderBy(r => r.Number))
        {
            var dispute = new HarvestLotCageDispute
            {
                LotId = lot.Id,
                SheetId = sheet.Id,
                Round = round,
                CageNumber = number,
                CooperativeKg = cooperativeKg,
                TraderKg = kg,
                TraderNote = note,
                ReportedAt = now,
                ReportedByAccountId = Trader(),
            };
            sheet.CageDisputes.Add(dispute);
            lots.AddCageDispute(dispute);
        }

        var numbers = reported.Select(r => r.Number).Order().ToList();
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.WeighingDisputed, lot, lot.Raft.ZoneId) with
        {
            After = new { Sheet = sheet.Code, Round = round, Cages = reported.OrderBy(r => r.Number).Select(r => new { r.Number, r.CooperativeKg, TraderKg = r.Kg, r.Note }).ToList() },
        });
        // The version moves, so a sheet read before the report cannot agree to the weighing as if nothing was reported.
        unitOfWork.MarkChanged(sheet);
        await notifier.DisputedAsync(lot, sheet, lot.Raft.ZoneId, SheetOrderFacts.TraderNameOf(sheet) ?? string.Empty, numbers, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, sheet, cancellationToken);
    }

    /// <summary>The lot and sheet tracked for the trader's cages: the trader's sheet (404 otherwise), the lot not Closed and the sheet not invoiced (MSG-GEN-09).</summary>
    private async Task<Result<(HarvestLot Lot, HarvestLotWeighingSheet Sheet)>> EditableAsync(Guid id, CancellationToken cancellationToken)
    {
        var found = await FindAsync(id, forEdit: true, cancellationToken);
        if (found is null)
        {
            return AppError.NotFound;
        }

        var (lot, sheet) = found.Value;
        if (await ClosedOrInvoicedAsync(lot, sheet, cancellationToken) is { } refused)
        {
            return refused;
        }

        return SheetWeighingMatch.Locked(sheet) is { } locked ? locked : (lot, sheet);
    }

    /// <summary>Runs a change of the trader's sheet under the lock of its lot; 404 for a sheet that is not theirs.</summary>
    private async Task<Result<WeighingSheetView>> AloneAsync(Guid id, Func<Task<Result<WeighingSheetView>>> work, CancellationToken cancellationToken) =>
        await FindAsync(id, forEdit: false, cancellationToken) is { } found
            ? await SheetWeighingMatch.AloneAsync(unitOfWork, found.Lot.Id, work, cancellationToken)
            : AppError.NotFound;

    private async Task<AppError?> ClosedOrInvoicedAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, CancellationToken cancellationToken)
    {
        if (lot.StatusId == StatusIds.HarvestLot.Closed)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        return (await lots.InvoicedSheetIdsAsync([sheet.Id], cancellationToken)).Contains(sheet.Id) ? HarvestSheetLoader.Invoiced(sheet) : null;
    }

    /// <summary>The sheet of the id and its lot when the sheet is the caller's: the id is a sheet's, or a lot's with a single sheet. Null (404) otherwise, so another trader's sheet is not told apart from none.</summary>
    private async Task<(HarvestLot Lot, HarvestLotWeighingSheet Sheet)?> FindAsync(Guid id, bool forEdit, CancellationToken cancellationToken)
    {
        var bySheet = forEdit ? await lots.GetForEditBySheetAsync(id, cancellationToken) : await lots.GetBySheetAsync(id, cancellationToken);
        if (bySheet is not null)
        {
            var sheet = bySheet.Sheets.First(s => s.Id == id);
            return IsTraderOf(sheet) ? (bySheet, sheet) : null;
        }

        var lot = forEdit ? await lots.GetForEditAsync(id, cancellationToken) : await lots.GetAsync(id, cancellationToken);
        return lot is { Sheets.Count: 1 } && IsTraderOf(lot.Sheets.First()) ? (lot, lot.Sheets.First()) : null;
    }

    private bool IsTraderOf(HarvestLotWeighingSheet sheet) => SheetOrderFacts.TraderAccountOf(sheet) == Trader();

    private Task<WeighingSheetView> SheetOfAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, CancellationToken cancellationToken) =>
        sheets.BuildAsync(lot, sheet, new SheetCaller(true, false), traderView: true, cancellationToken);

    private Guid Trader() => currentUser.AccountId ?? throw new InvalidOperationException("A trader's weighing needs an authenticated caller.");
}
