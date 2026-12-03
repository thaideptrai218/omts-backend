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
/// Completes the weighing of a lot from the cages weighed at the port (owner decision of 24/11/2026; <see cref="HarvestLotCageService"/> saves them one by one): the kg of each product line is the sum of
/// its cages (or the kg of the lot the sum of every cage, when it has no lines), they replace the estimate for every figure, and the lot becomes for sale (Awaiting weighing to Open). A Zone Manager of the
/// lot's zone, any of them and not only who recorded it, or the Cooperative Owner; never an Accountant (§I.4.4). A lot that is Open or Reopened is completed again the same way after a cage was corrected:
/// the Harvest rows of the product ledger are undone and written at the new kg, and nothing else on the ledger changes. The weighing is audited with its before and after values; the days before automatic
/// close count from the day of the latest weighing of a lot that was never reopened. The crew is not checked out by a weighing. A lot whose orders come from a purchase request the Owner has not
/// accepted yet is not weighed (<see cref="HarvestLotRequestGuard"/>). For a lot of a trader, completing sends the weighing to the trader (owner decision of 02/12/2026); while the trader's report of
/// wrong cages waits, completing answers every cage of it: weighed again when its kg changed, else kept, which needs a reason, as a cage left out or taken off does (MSG-GEN-01 on
/// <c>Cage {n} answer</c>). Fewer or more cages than counted at the harvest complete too (owner decision of 02/12/2026); the app warns which and the trader is told.
/// </summary>
public sealed class HarvestLotWeighingService(
    IHarvestLotRepository lots,
    HarvestLotProductLineService productLines,
    HarvestLotViews views,
    HarvestLotRequestGuard requests,
    HarvestWeighingNotifier notifier,
    ZoneAccessGuard zoneAccess,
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

    public Task<Result<HarvestLotChanged>> WeighAsync(Guid lotId, WeighHarvestLotRequest request, CancellationToken cancellationToken) =>
        LotWeighingMatch.AloneAsync(unitOfWork, lotId, () => WeighCoreAsync(lotId, request, cancellationToken), cancellationToken);

    private async Task<Result<HarvestLotChanged>> WeighCoreAsync(Guid lotId, WeighHarvestLotRequest request, CancellationToken cancellationToken)
    {
        unitOfWork.DiscardChanges();
        request = await stamp.ForCallerAsync(request, cancellationToken);
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null)
        {
            return AppError.NotFound;
        }

        if (!await zoneAccess.IsCooperativeOwnerAsync(cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (lot.StatusId is not (StatusIds.HarvestLot.AwaitingWeighing or StatusIds.HarvestLot.Open or StatusIds.HarvestLot.Reopened))
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        if (LotWeighingMatch.Locked(lot) is { } locked)
        {
            return locked;
        }

        if (await requests.EnsureAcceptedAsync(lot, cancellationToken) is { } notAccepted)
        {
            return notAccepted;
        }

        var now = timeProvider.GetUtcNow();
        var read = Read(lot, request, now);
        if (!read.IsSuccess)
        {
            return read.Error!;
        }

        if (await rowVersions.CheckAsync(lot, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var answering = LotWeighingRounds.Open(lot);
        var notes = (request.Answers ?? []).Where(a => a.CageNumber is not null).GroupBy(a => a.CageNumber!.Value)
            .ToDictionary(g => g.Key, g => LotWeighingRounds.Clean(g.Last().Note));
        var answers = new FieldCheck();
        var answered = new List<(HarvestLotCageDispute Dispute, CageDisputeAnswer Answer, decimal Kg, string? Note)>();
        foreach (var dispute in answering)
        {
            var note = notes.GetValueOrDefault(dispute.CageNumber);
            var answer = LotWeighingRounds.AnswerTo(dispute, lot.Cages.FirstOrDefault(c => c.Number == dispute.CageNumber)?.Kg, note);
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

        var (at, kgByLine, totalKg) = read.Value!;
        var again = lot.WeighedKg is not null;
        var before = HarvestLotAudit.WeighingFacts(lot, statusCatalog.CodeOf(lot.StatusId));
        if (lot.ProductLines.Count > 0)
        {
            await productLines.WeighAsync(lot, lot.Raft.Code, kgByLine, cancellationToken);
        }

        lot.WeighedKg = totalKg;
        lot.WeighedAt = at;
        lot.WeighedOn = BusinessClock.ToBusinessDate(at);
        lot.WeighedByAccountId = currentUser.AccountId;
        lot.StatusId = lot.StatusId == StatusIds.HarvestLot.AwaitingWeighing ? StatusIds.HarvestLot.Open : lot.StatusId;
        audit.Record(HarvestLotAudit.Entry(again ? HarvestLotAudit.Reweighed : HarvestLotAudit.Weighed, lot, lot.Raft.ZoneId) with
        {
            Before = before,
            After = HarvestLotAudit.WeighingFacts(lot, statusCatalog.CodeOf(lot.StatusId)),
        });
        foreach (var (dispute, answer, kg, note) in answered)
        {
            dispute.Answer = answer;
            dispute.AnswerKg = kg;
            dispute.AnswerNote = note;
            dispute.AnsweredAt = now;
            dispute.AnsweredByAccountId = currentUser.AccountId;
        }

        unitOfWork.MarkChanged(lot);
        if ((await lots.OrdersOfAsync([lot.Id], cancellationToken))[lot.Id].Trader is { } trader)
        {
            await notifier.SentAsync(lot, trader.AccountId, answering, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved("Harvest lot");
        return new HarvestLotChanged(await views.ViewAsync(lot, lot.Raft, cancellationToken), saved.Text, saved.Code);
    }

    /// <summary>
    /// MSG-GEN-01 naming each invalid field: the time of the weighing, no cage weighed (<c>Cages</c>), a cage whose product is not a line of the lot (<c>Cage {number} product</c>, after a correction of
    /// the lines) and a line with no cage (<c>Line {n} cages</c>); else the kg of each line, summed from its cages, and of the lot.
    /// </summary>
    private static Result<(DateTimeOffset At, IReadOnlyDictionary<int, decimal> KgByLine, decimal TotalKg)> Read(HarvestLot lot, WeighHarvestLotRequest request, DateTimeOffset now)
    {
        var check = new FieldCheck();
        var at = request.WeighedAt?.ToOffset(BusinessClock.UtcOffset) ?? now.ToOffset(BusinessClock.UtcOffset);
        check.Check(at >= lot.HarvestedAt && at <= now + PurchaseReceiptValidator.ClockTolerance, WeighedAtField);

        var cages = lot.Cages.OrderBy(c => c.Number).ToList();
        check.Check(cages.Count > 0, CagesField);
        var kgByLine = new Dictionary<int, decimal>();
        decimal total;
        if (lot.ProductLines.Count == 0)
        {
            // A lot with no lines weighs as one: every cage counts, and none can name a product.
            foreach (var cage in cages.Where(c => c.ProductId is not null))
            {
                check.Check(false, HarvestLotCageService.CageProductField(cage.Number));
            }

            total = cages.Sum(c => c.Kg);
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
                var kg = cages.Where(c => c.ProductId == line.ProductId).Sum(c => c.Kg);
                check.Check(kg > 0m, $"Line {line.LineNumber} cages");
                kgByLine[line.LineNumber] = kg;
            }

            total = kgByLine.Values.Sum();
        }

        // The column holds up to 18 digits: a sum above it would fail the save instead of being told.
        check.Check(total <= PurchaseReceiptValidator.MaxQuantity, WeighedKgField);
        if (!check.IsValid)
        {
            return check.ToError();
        }

        return (at, kgByLine, total);
    }
}
