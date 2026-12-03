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
/// The trader's side of the weighing at the port (owner decision of 24/11/2026): the trader of a lot (<see cref="Common.Models.HarvestLotOrders.Trader"/>) weighs every cage beside the cooperative on
/// their own phone, and agrees to the weighing once the cooperative completed it and every cage matches (decision of 03/12/2026: one scale at the port, so either side corrects what it typed wrong). The trader is
/// not shown the cooperative's kg before recording every cage the cooperative weighed. The Owner then closes the weighing (<see cref="HarvestLotWeighingClosingService"/>), and only then is the lot invoiced.
/// The API checks that the caller is a trader; a lot that is not theirs answers as not found (only the trader's own data). Instead of agreeing, the trader may report cages weighed wrong with their own kg
/// (owner decision of 02/12/2026); the cooperative answers them when it completes the weighing again (<see cref="HarvestLotWeighingService"/>).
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

    /// <summary>Two cages weighed at the same time on one lot take the same number; the loser reads the lot again and takes the next one.</summary>
    private const int MaxNumberAttempts = 3;

    /// <summary>The trader's lots, the latest harvest first.</summary>
    public async Task<Paged<TraderWeighingRow>> PageAsync(int page, int pageSize, CancellationToken cancellationToken)
    {
        // The page number is capped so the offset cannot overflow.
        var (pageNumber, size) = (Math.Clamp(page, 1, int.MaxValue / MaxPageSize), Math.Clamp(pageSize, 1, MaxPageSize));
        var all = await lots.ListOfTraderAsync(Trader(), cancellationToken);
        var shown = all.Skip((pageNumber - 1) * size).Take(size).ToList();
        var orders = await lots.OrdersOfAsync([.. shown.Select(l => l.Id)], cancellationToken);
        var items = shown.Select(lot => new TraderWeighingRow(
            lot.Id, lot.LotCode, lot.HarvestedAt, orders[lot.Id].OrderCodes, lot.ProductLines.OrderBy(l => l.LineNumber).FirstOrDefault()?.Product?.Name,
            lot.Cages.Count, LotWeighingMatch.HidesCooperativeKg(lot) ? null : lot.Cages.Sum(c => c.Kg), lot.TraderCages.Count, lot.TraderCages.Sum(c => c.Kg),
            LotWeighingMatch.HidesCooperativeKg(lot) ? null : lot.WeighedKg, lot.WeighedAt, lot.StatusId,
            statusCatalog.DisplayNameOf(lot.StatusId), lot.IsWeighingAgreed || lot.IsWeighingClosed, !lot.IsWeighingAgreed && !lot.IsWeighingClosed, LotWeighingRounds.Stage(lot, [.. lot.Cages]))).ToList();
        return new Paged<TraderWeighingRow>(items, pageNumber, size, all.Count);
    }

    public async Task<Result<LotWeighingSheet>> SheetAsync(Guid lotId, CancellationToken cancellationToken)
    {
        var lot = await lots.GetAsync(lotId, cancellationToken);
        return lot is not null && await IsTraderOfAsync(lot, cancellationToken) ? await SheetOfAsync(lot, cancellationToken) : AppError.NotFound;
    }

    /// <summary>Weighs one of the trader's cages: the number asked for or the lowest not weighed yet (<see cref="LotCageSlots"/>) and the kg. A <c>clientOperationId</c> already saved on the lot answers the sheet as it is.</summary>
    public async Task<Result<LotWeighingSheet>> AddCageAsync(Guid lotId, AddTraderCageRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => AddCageCoreAsync(lotId, request, cancellationToken), cancellationToken);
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

    private async Task<Result<LotWeighingSheet>> AddCageCoreAsync(Guid lotId, AddTraderCageRequest request, CancellationToken cancellationToken)
    {
        // Forgets the rows of a lost attempt, so the next one reads the numbers taken meanwhile.
        unitOfWork.DiscardChanges();
        var editable = await EditableAsync(lotId, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var lot = editable.Value!;
        if (request.ClientOperationId is { } operation && lot.TraderCages.Any(c => c.ClientOperationId == operation))
        {
            return await SheetOfAsync(lot, cancellationToken);
        }

        var check = new FieldCheck();
        check.Check(InvoiceMoney.IsKg(request.Kg), KgField);
        if (!check.IsValid)
        {
            return check.ToError();
        }

        var number = LotCageSlots.Next(lot.TraderCages.Select(c => c.Number), LotCageSlots.Of(lot), request.Number);
        if (!number.IsSuccess)
        {
            return number.Error!;
        }

        var cage = new HarvestLotTraderCage
        {
            LotId = lot.Id,
            Number = number.Value,
            Kg = request.Kg!.Value,
            WeighedAt = timeProvider.GetUtcNow(),
            WeighedByAccountId = Trader(),
            ClientOperationId = request.ClientOperationId,
        };
        lot.TraderCages.Add(cage);
        lots.AddTraderCage(cage);
        LotWeighingMatch.WithdrawAgreement(lot);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    /// <summary>Weighs one of the trader's cages again; it keeps its number.</summary>
    public Task<Result<LotWeighingSheet>> UpdateCageAsync(Guid lotId, Guid cageId, UpdateTraderCageRequest request, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => UpdateCageCoreAsync(lotId, cageId, request, cancellationToken), cancellationToken);

    private async Task<Result<LotWeighingSheet>> UpdateCageCoreAsync(Guid lotId, Guid cageId, UpdateTraderCageRequest request, CancellationToken cancellationToken)
    {
        unitOfWork.DiscardChanges();
        var editable = await EditableAsync(lotId, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var lot = editable.Value!;
        if (lot.TraderCages.FirstOrDefault(c => c.Id == cageId) is not { } cage)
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
        LotWeighingMatch.WithdrawAgreement(lot);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    /// <summary>Takes one of the trader's cages off the sheet; its number is not given again.</summary>
    public Task<Result<LotWeighingSheet>> RemoveCageAsync(Guid lotId, Guid cageId, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => RemoveCageCoreAsync(lotId, cageId, cancellationToken), cancellationToken);

    private async Task<Result<LotWeighingSheet>> RemoveCageCoreAsync(Guid lotId, Guid cageId, CancellationToken cancellationToken)
    {
        unitOfWork.DiscardChanges();
        var editable = await EditableAsync(lotId, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var lot = editable.Value!;
        if (lot.TraderCages.FirstOrDefault(c => c.Id == cageId) is not { } cage)
        {
            return AppError.NotFound;
        }

        lot.TraderCages.Remove(cage);
        lots.RemoveTraderCage(cage);
        LotWeighingMatch.WithdrawAgreement(lot);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    /// <summary>
    /// The trader agrees to the cooperative's completed weighing, at the cooperative's kg whatever the trader's own cages say. 409 MSG-GEN-09 while the weighing is not completed, a cage waits for
    /// completing again, or the lot is Closed; MSG06 when the weighing was completed again since the sheet was read. Agreeing again to the same weighing changes nothing.
    /// </summary>
    public Task<Result<LotWeighingSheet>> AgreeAsync(Guid lotId, AgreeLotWeighingRequest request, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => AgreeCoreAsync(lotId, request, cancellationToken), cancellationToken);

    private async Task<Result<LotWeighingSheet>> AgreeCoreAsync(Guid lotId, AgreeLotWeighingRequest request, CancellationToken cancellationToken)
    {
        unitOfWork.DiscardChanges();
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null || !await IsTraderOfAsync(lot, cancellationToken))
        {
            return AppError.NotFound;
        }

        // Before the version: a retry after a lost answer finds the agreement saved, whose save moved the version.
        if (lot.IsWeighingAgreed || lot.IsWeighingClosed)
        {
            return await SheetOfAsync(lot, cancellationToken);
        }

        if (await rowVersions.CheckAsync(lot, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (lot.StatusId == StatusIds.HarvestLot.Closed)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        if (lot.WeighedKg is not { } weighedKg || lot.WeighedAt is not { } weighedAt || LotWeighingSheetBuilder.NeedsCompleting(lot, [.. lot.Cages]))
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Weighing of harvest lot {lot.LotCode}", "not completed"));
        }

        if (LotWeighingMatch.Mismatched(lot) is { Count: > 0 } mismatched)
        {
            // A trader who has not finished is not told which cages differ: that would show the cooperative's kg.
            return LotWeighingMatch.TraderFinished(lot) ? LotWeighingMatch.NotMatching(lot, mismatched) : NotFinished(lot);
        }

        lot.WeighingAgreedAt = timeProvider.GetUtcNow();
        lot.WeighingAgreedByAccountId = Trader();
        lot.WeighingAgreedKg = weighedKg;
        lot.WeighingAgreedFor = weighedAt;
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.WeighingAgreed, lot, lot.Raft.ZoneId) with
        {
            After = new { lot.WeighingAgreedKg, lot.WeighingAgreedFor, TraderCages = lot.TraderCages.Count, TraderCagesKg = lot.TraderCages.Sum(c => c.Kg) },
        });
        unitOfWork.MarkChanged(lot);
        await notifier.AgreedAsync(lot, await TraderNameAsync(lot, cancellationToken), weighedKg, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    /// <summary>
    /// The trader reports cages of the cooperative's completed weighing as weighed wrong or left out, each with the kg the trader says it has and a note (owner decision of 02/12/2026): a new report
    /// (round) that waits for the cooperative, who is told. 409 MSG-GEN-09 while the weighing is not completed, a cage waits for completing again, the trader already agreed to it or a report already waits, or the
    /// lot is Closed; MSG06 when the weighing was sent again since the sheet was read; MSG-GEN-01 on <c>Cages</c> (none, or a cage twice), <c>Cage {n}</c> (not a cage of the sheet),
    /// <c>Cage {n} kg</c> and <c>Cage {n} note</c> (over 500 characters).
    /// </summary>
    public Task<Result<LotWeighingSheet>> DisputeAsync(Guid lotId, DisputeLotWeighingRequest request, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => DisputeCoreAsync(lotId, request, cancellationToken), cancellationToken);

    private async Task<Result<LotWeighingSheet>> DisputeCoreAsync(Guid lotId, DisputeLotWeighingRequest request, CancellationToken cancellationToken)
    {
        unitOfWork.DiscardChanges();
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null || !await IsTraderOfAsync(lot, cancellationToken))
        {
            return AppError.NotFound;
        }

        if (await rowVersions.CheckAsync(lot, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (lot.StatusId == StatusIds.HarvestLot.Closed)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        var cages = lot.Cages.ToList();
        var stage = LotWeighingRounds.Stage(lot, cages);
        if (stage != LotWeighingStage.AwaitingTrader)
        {
            var state = stage switch
            {
                LotWeighingStage.Agreed => "agreed by the trader",
                LotWeighingStage.AwaitingCooperative => "awaiting the cooperative's answer to the cages reported",
                _ => "not completed",
            };
            return AppError.Conflict(UserMessages.WrongStatus($"Weighing of harvest lot {lot.LotCode}", state));
        }

        if (!LotWeighingMatch.TraderFinished(lot))
        {
            return NotFinished(lot);
        }

        var entries = request.Cages ?? [];
        var check = new FieldCheck();
        check.Check(entries.Count > 0 && entries.All(e => e.Number is not null) && entries.Select(e => e.Number).Distinct().Count() == entries.Count, CagesField);
        var reported = new List<(int Number, decimal CooperativeKg, decimal Kg, string? Note)>();
        foreach (var entry in entries.Where(e => e.Number is not null))
        {
            var number = entry.Number!.Value;
            var note = LotWeighingRounds.Clean(entry.Note);
            check.Check(LotWeighingRounds.MayReport(lot, number), CageField(number));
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

        var round = lot.CageDisputes.Count == 0 ? 1 : lot.CageDisputes.Max(d => d.Round) + 1;
        var now = timeProvider.GetUtcNow();
        foreach (var (number, cooperativeKg, kg, note) in reported.OrderBy(r => r.Number))
        {
            var dispute = new HarvestLotCageDispute
            {
                LotId = lot.Id,
                Round = round,
                CageNumber = number,
                CooperativeKg = cooperativeKg,
                TraderKg = kg,
                TraderNote = note,
                ReportedAt = now,
                ReportedByAccountId = Trader(),
            };
            lot.CageDisputes.Add(dispute);
            lots.AddCageDispute(dispute);
        }

        var numbers = reported.Select(r => r.Number).Order().ToList();
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.WeighingDisputed, lot, lot.Raft.ZoneId) with
        {
            After = new { Round = round, Cages = reported.OrderBy(r => r.Number).Select(r => new { r.Number, r.CooperativeKg, TraderKg = r.Kg, r.Note }).ToList() },
        });
        // The version moves, so a sheet read before the report cannot agree to the weighing as if nothing was reported.
        unitOfWork.MarkChanged(lot);
        await notifier.DisputedAsync(lot, await TraderNameAsync(lot, cancellationToken), numbers, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await SheetOfAsync(lot, cancellationToken);
    }

    private async Task<string> TraderNameAsync(HarvestLot lot, CancellationToken cancellationToken) =>
        (await lots.OrdersOfAsync([lot.Id], cancellationToken))[lot.Id].Trader?.Name ?? string.Empty;

    /// <summary>The lot tracked for the trader's cages: the trader's lot (404 otherwise), not Closed (MSG-GEN-09).</summary>
    private async Task<Result<HarvestLot>> EditableAsync(Guid lotId, CancellationToken cancellationToken)
    {
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null || !await IsTraderOfAsync(lot, cancellationToken))
        {
            return AppError.NotFound;
        }

        if (lot.StatusId == StatusIds.HarvestLot.Closed)
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        if (LotWeighingMatch.Locked(lot) is { } locked)
        {
            return locked;
        }

        return lot;
    }

    private async Task<bool> IsTraderOfAsync(HarvestLot lot, CancellationToken cancellationToken) =>
        (await lots.OrdersOfAsync([lot.Id], cancellationToken))[lot.Id].Trader?.AccountId == Trader();

    private static AppError NotFinished(HarvestLot lot) =>
        LotWeighingMatch.Refused($"Bạn chưa nhập đủ các lồng HTX đã cân ở lô {lot.LotCode}.", LotWeighingMatch.TraderNotFinishedReason, lot);

    private Task<LotWeighingSheet> SheetOfAsync(HarvestLot lot, CancellationToken cancellationToken) => sheets.BuildAsync(lot, canEdit: true, traderView: true, cancellationToken);

    private Guid Trader() => currentUser.AccountId ?? throw new InvalidOperationException("A trader's weighing needs an authenticated caller.");
}
