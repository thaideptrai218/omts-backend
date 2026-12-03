using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.Purchasing.Receipts;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// Completes the weighing of a sheet from the cages weighed at the port (owner decision of 24/11/2026; <see cref="HarvestLotCageService"/> saves them one by one): the kg of the sheet are the sum of its cages, the
/// weighed kg of the lot become the sum of its completed sheets (<see cref="LotWeighingTotals"/>), they replace the estimate for every figure, and the lot becomes for sale on the first completed sheet (Awaiting weighing to
/// Open). A Zone Manager of the lot's zone, any of them and not only who recorded it, or the Cooperative Owner; never an Accountant (§I.4.4). A sheet that is completed again after a cage was corrected is completed
/// the same way: the Harvest rows of the product ledger of the lot are undone and written at the new kg of the lot, which moves the stock by what the sheet changed and nothing else on the ledger; a completion that
/// leaves the kg of the lot as they were writes nothing. The weighing is audited with its before and after values; the days before automatic close count from the day of the latest weighing of a lot that was never reopened.
/// The crew is not checked out by a weighing. A sheet whose order comes from a purchase request the Owner has not accepted yet is not weighed (<see cref="HarvestLotRequestGuard"/>), and one with an invoice does not
/// change. For a sheet of a trader, completing sends the weighing to the trader (owner decision of 02/12/2026); while the trader's report of wrong cages waits, completing answers every cage of it: weighed again
/// when its kg changed, else kept, which needs a reason, as a cage left out or taken off does (MSG-GEN-01 on <c>Cage {n} answer</c>). Fewer or more cages than counted at the harvest complete too (owner decision of
/// 02/12/2026); the app warns which and the trader is told.
/// </summary>
public sealed class HarvestLotWeighingService(
    HarvestSheetLoader loader,
    HarvestLotProductLineService productLines,
    HarvestLotViews views,
    LotWeighingSheetBuilder sheetViews,
    HarvestWeighingNotifier notifier,
    DocumentStampPolicy stamp,
    RowVersionGuard rowVersions,
    IStatusCatalog statusCatalog,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string WeighedAtField = "Weighed at";
    public const string WeighedKgField = "Weighed kg";
    public const string CagesField = "Cages";

    /// <summary>The MSG-GEN-01 field of a cage the trader reported that has no answer: kept at the same kg, left out or taken off the sheet without a reason (or a reason over 500 characters).</summary>
    public static string AnswerField(int number) => $"Cage {number} answer";

    /// <param name="sheetId">The sheet; null for the lot-level route, which completes the only sheet of the lot.</param>
    public async Task<Result<WeighingSheetWeighed>> WeighAsync(Guid lotId, Guid? sheetId, WeighHarvestLotRequest request, CancellationToken cancellationToken)
    {
        var stamped = await stamp.ForCallerAsync(request, cancellationToken);
        return await SheetWeighingMatch.AloneAsync(unitOfWork, lotId, () => WeighCoreAsync(lotId, sheetId, stamped, cancellationToken), cancellationToken);
    }

    private async Task<Result<WeighingSheetWeighed>> WeighCoreAsync(Guid lotId, Guid? sheetId, WeighHarvestLotRequest request, CancellationToken cancellationToken)
    {
        var editable = await loader.ForEditAsync(lotId, sheetId, weighing: true, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var (lot, sheet) = (editable.Value!.Lot, editable.Value.Sheet);
        var now = timeProvider.GetUtcNow();
        var read = Read(lot, sheet, request, now);
        if (!read.IsSuccess)
        {
            return read.Error!;
        }

        if (await rowVersions.CheckAsync(sheet, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var answering = LotWeighingRounds.Open(sheet);
        var notes = (request.Answers ?? []).Where(a => a.CageNumber is not null).GroupBy(a => a.CageNumber!.Value)
            .ToDictionary(g => g.Key, g => LotWeighingRounds.Clean(g.Last().Note));
        var answers = new FieldCheck();
        var answered = new List<(HarvestLotCageDispute Dispute, CageDisputeAnswer Answer, decimal Kg, string? Note)>();
        foreach (var dispute in answering)
        {
            var note = notes.GetValueOrDefault(dispute.CageNumber);
            var answer = LotWeighingRounds.AnswerTo(dispute, sheet.Cages.FirstOrDefault(c => c.Number == dispute.CageNumber)?.Kg, note);
            answers.Check(answer is not null, AnswerField(dispute.CageNumber));
            if (answer is { } given)
            {
                answered.Add((dispute, given.Answer, given.Kg, note));
            }
        }

        if (!answers.IsValid)
        {
            return answers.ToError();
        }

        var (at, totalKg) = read.Value!;
        var again = sheet.WeighedKg is not null;
        var before = HarvestLotAudit.WeighingFacts(lot, sheet, statusCatalog.CodeOf(lot.StatusId));
        sheet.WeighedKg = totalKg;
        sheet.WeighedAt = at;
        sheet.WeighedOn = BusinessClock.ToBusinessDate(at);
        sheet.WeighedByAccountId = currentUser.AccountId;
        if (lot.ProductLines.Count > 0)
        {
            // Before the lot takes its new figures: the ledger is undone only for a lot that was weighed before.
            await productLines.WeighAsync(lot, lot.Raft.Code, LotWeighingTotals.KgByLine(lot), cancellationToken);
        }

        LotWeighingTotals.Apply(lot);
        lot.StatusId = lot.StatusId == StatusIds.HarvestLot.AwaitingWeighing ? StatusIds.HarvestLot.Open : lot.StatusId;
        audit.Record(HarvestLotAudit.Entry(again ? HarvestLotAudit.Reweighed : HarvestLotAudit.Weighed, lot, lot.Raft.ZoneId) with
        {
            Before = before,
            After = HarvestLotAudit.WeighingFacts(lot, sheet, statusCatalog.CodeOf(lot.StatusId)),
        });
        foreach (var (dispute, answer, kg, note) in answered)
        {
            dispute.Answer = answer;
            dispute.AnswerKg = kg;
            dispute.AnswerNote = note;
            dispute.AnsweredAt = now;
            dispute.AnsweredByAccountId = currentUser.AccountId;
        }

        unitOfWork.MarkChanged(sheet);
        unitOfWork.MarkChanged(lot);
        if (SheetOrderFacts.TraderAccountOf(sheet) is { } trader)
        {
            await notifier.SentAsync(lot, sheet, trader, answering, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved("Harvest lot");
        return new WeighingSheetWeighed(
            await views.ViewAsync(lot, lot.Raft, cancellationToken),
            await sheetViews.BuildAsync(lot, sheet, await loader.CallerAsync(lot, cancellationToken), traderView: false, cancellationToken),
            saved.Text, saved.Code);
    }

    /// <summary>
    /// MSG-GEN-01 naming each invalid field: the time of the weighing, no cage weighed on the sheet (<c>Cages</c>), a cage whose product is not a line of the lot (<c>Cage {number} product</c>, after a correction of
    /// the lines) and a line with no cage on the sheet (<c>Line {n} cages</c>, a lot that still has several lines); else the kg of the sheet, summed from its cages.
    /// </summary>
    private static Result<(DateTimeOffset At, decimal TotalKg)> Read(HarvestLot lot, HarvestLotWeighingSheet sheet, WeighHarvestLotRequest request, DateTimeOffset now)
    {
        var check = new FieldCheck();
        var at = request.WeighedAt?.ToOffset(BusinessClock.UtcOffset) ?? now.ToOffset(BusinessClock.UtcOffset);
        check.Check(at >= lot.HarvestedAt && at <= now + PurchaseReceiptValidator.ClockTolerance, WeighedAtField);

        var cages = sheet.Cages.OrderBy(c => c.Number).ToList();
        check.Check(cages.Count > 0, CagesField);
        if (lot.ProductLines.Count == 0)
        {
            // A lot with no lines weighs as one: every cage counts, and none can name a product.
            foreach (var cage in cages.Where(c => c.ProductId is not null))
            {
                check.Check(false, HarvestLotCageService.CageProductField(cage.Number));
            }
        }
        else
        {
            var products = lot.ProductLines.Select(l => l.ProductId).ToHashSet();
            foreach (var cage in cages.Where(c => c.ProductId is not { } productId || !products.Contains(productId)))
            {
                check.Check(false, HarvestLotCageService.CageProductField(cage.Number));
            }

            // Every line needs at least one cage: its weighed kg is above 0, as the ledger writes one Harvest row per line.
            foreach (var line in lot.ProductLines.OrderBy(l => l.LineNumber))
            {
                check.Check(cages.Where(c => c.ProductId == line.ProductId).Sum(c => c.Kg) > 0m, $"Line {line.LineNumber} cages");
            }
        }

        var total = cages.Sum(c => c.Kg);
        // The column holds up to 18 digits: a sum above it would fail the save instead of being told.
        check.Check(total + lot.Sheets.Where(s => s.Id != sheet.Id).Sum(s => s.WeighedKg ?? 0m) <= PurchaseReceiptValidator.MaxQuantity, WeighedKgField);
        if (!check.IsValid)
        {
            return check.ToError();
        }

        return (at, total);
    }
}
