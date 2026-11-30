using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Files;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// HARVEST-01.1 correct a lot with a reason while its cycle is Open (BR-HARVEST-05): a Zone Manager what they recorded, the Cooperative Owner any lot, also one on an invoice. The Owner is not told again.
/// The lot code, the harvest date and time and the kg per cage copied at record time never change. A lot carries a version (NFR-09): everything is checked before the uploads, so a refused request stores
/// nothing, and again after them, which can take minutes at sea. The cycle row is part of the save, as the lane states depend on it. A Published lot shows the correction at once, and the audit row names it (BR-TRACE-05).
/// </summary>
public sealed class HarvestLotCorrectionService(
    IHarvestLotRepository lots,
    HarvestLotEditReader edits,
    HarvestLotProductLineService productLines,
    IHarvestPlanRepository harvestPlans,
    RecordPhotoStore photoStore,
    UploadedFileSaver fileSaver,
    RowVersionGuard rowVersions,
    HarvestLotNotifier notifier,
    HarvestLotViews views,
    RecordCrewService crews,
    RecordCrewAssignmentService crewAssignments,
    LanePercentGuard percents,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    /// <summary>The reason of the MSG-GEN-09 that refuses another number of cages for a recorded lot.</summary>
    public const string CagesLockedReason = "CAGES_LOCKED";

    private sealed record Checked(
        HarvestLot Lot, Raft Raft, HarvestLotFields Fields, HarvestLotLaneFacts Facts, List<HarvestLotPhoto> Kept, IReadOnlyList<ValidatedFile> Files, IReadOnlyList<ResolvedProductLine>? Lines,
        IReadOnlyList<Domain.Entities.Identity.Employee>? Crew, IReadOnlyDictionary<Guid, decimal?> Shares);

    private sealed record Applied(HarvestLot Lot, Raft Raft, List<string> RemovedKeys, bool Changed, bool EveryHarvested, IReadOnlyList<Domain.Entities.Identity.Employee> CrewAdded);

    public async Task<Result<HarvestLotSaved>> CorrectAsync(Guid lotId, CorrectHarvestLotRequest request, IReadOnlyList<IncomingFile> newPhotos, CancellationToken cancellationToken)
    {
        // Ordinal, as the key was stored: another spelling is not this file.
        var keep = (request.KeepPhotoKeys ?? []).Where(k => !string.IsNullOrEmpty(k)).Select(k => k!).ToHashSet(StringComparer.Ordinal);

        // A first look: a request that will be refused stores nothing.
        var seen = await CheckAsync(lotId, request, keep, newPhotos, cancellationToken);
        if (!seen.IsSuccess)
        {
            return seen.Error!;
        }

        var uploaded = await photoStore.UploadAllAsync(FileCategories.HarvestLotPhotos, seen.Value!.Files, cancellationToken);
        if (!uploaded.IsSuccess)
        {
            return uploaded.Error!;
        }

        var keys = uploaded.Value!;
        unitOfWork.DiscardChanges();
        var applied = await photoStore.PrepareSaveAsync(keys, () => ApplyAsync(lotId, request, keep, keys, cancellationToken));
        if (!applied.IsSuccess)
        {
            return applied.Error!;
        }

        var done = applied.Value!;
        if (done.Changed)
        {
            await SaveAsync(keys, done.RemovedKeys, cancellationToken);
        }

        var saved = UserMessages.Saved("Harvest lot");
        return new HarvestLotSaved(await views.ViewAsync(done.Lot, done.Raft, cancellationToken), done.EveryHarvested, RowVersionGuard.Encode(done.Lot.Cycle.RowVersion), saved.Text, saved.Code, HarvestQuantityRules.KgWarnings(done.Lot.CageCount, done.Lot.KgPerCage, done.Lot.EstimatedKg),
            CrewAssignment: done.CrewAdded.Count == 0 ? null : await crewAssignments.AssignAsync(done.Lot.HarvestDate, done.Raft.ZoneId, done.Raft.Id, WorkDayPlanKind.Harvest, done.CrewAdded, cancellationToken));
    }

    /// <summary>
    /// The whole check against the rows as they are now: access, the state of the cycle, a version that is not the current one, the fields, then a version missing or unreadable.
    /// A form read before another save is told so first (NFR-09): its kept keys and lanes were never judged against that save, so they are not its mistake.
    /// </summary>
    private async Task<Result<Checked>> CheckAsync(
        Guid lotId, CorrectHarvestLotRequest request, HashSet<string> keep, IReadOnlyList<IncomingFile> newPhotos, CancellationToken cancellationToken, int uploadedCount = 0)
    {
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null)
        {
            return AppError.NotFound;
        }

        if (await edits.RefusalAsync(lot, cancellationToken) is { } refused)
        {
            return refused;
        }

        var version = await rowVersions.CheckAsync(lot, request.RowVersion, cancellationToken);
        if (version is { Kind: ErrorKind.Conflict })
        {
            return version;
        }

        var (raft, facts) = await edits.FactsAsync(lot, cancellationToken);
        var kept = lot.Photos.Where(p => keep.Contains(p.FileKey)).ToList();
        // Harvest photos are optional: 0 to 3 after the correction (owner decision of 26/11/2026).
        var (files, photoHint) = HarvestLotFieldReader.ReadPhotos(newPhotos, request.OtherFilePart, kept.Count + uploadedCount, kept.Count == keep.Count);

        // The product lines replace the lines of the lot, and the cages and kg of the lot are their sums; a lot that has lines is never left without them.
        // BR-HARVEST-02: left out, the estimate stays, unless the cages changed: then it is worked out again with the kg per cage of the lot, never the current setting.
        var estimatedKg = request.EstimatedKg ?? (request.CageCount == lot.CageCount ? lot.EstimatedKg : null);
        // A lot holds one product: a lot that has its line and a form that sends none keeps that product, with the cages and kg of the form.
        var sentLines = request.ProductLines;
        if (sentLines is null && lot.ProductLines.Count == 1 && request is { ProductLinesAreUnreadable: false, EstimatedKgIsUnreadable: false, CageCount: { } formCages })
        {
            sentLines = [new HarvestProductLineInput(lot.ProductLines.Single().ProductId, formCages, estimatedKg)];
        }

        var (lines, lineError) = await productLines.ResolveAsync(
            sentLines, request.ProductLinesAreUnreadable, lot.KgPerCage, lot.ProductLines.Select(l => l.ProductId).ToHashSet(), cancellationToken);
        if (lineError is null && lines is null && lot.ProductLines.Count > 0)
        {
            lineError = AppError.InvalidFields([HarvestLotProductLineService.LinesField]);
        }

        var fields = new RecordHarvestRequest(request.LaneNumbers, request.FinishedLaneNumbers, request.CageCount, estimatedKg, request.EstimatedKgIsUnreadable, request.OtherFilePart);
        if (lines is not null)
        {
            var (cages, kg) = HarvestLotProductLineService.Totals(lines);
            fields = fields with { CageCount = cages, EstimatedKg = kg, EstimatedKgIsUnreadable = false };
        }

        // The cages counted at the harvest are the cages weighed at the port and are locked once recorded (owner decision of 30/11/2026); a miscount is fixed by removing the lot and recording it again.
        if (fields.CageCount is { } cagesSent && cagesSent != lot.CageCount)
        {
            return new AppError(
                ErrorKind.Conflict,
                UserMessages.HarvestRefused($"Số lồng của lô {lot.LotCode} đã khóa sau khi ghi thu hoạch ({lot.CageCount:0.##} lồng). Nếu đếm nhầm, hãy xóa lô rồi ghi thu hoạch lại."),
                new Dictionary<string, object?> { ["reasonCode"] = CagesLockedReason, ["lotCode"] = lot.LotCode });
        }

        var correction = new HarvestLotCorrectionInput(request.Reason, facts.FinishedHint(request.FinishedLaneNumbers), null, lot.CageCount, lot.EstimatedKg, lot.Lanes.Select(l => l.LaneId).ToHashSet());
        if (HarvestLotFieldReader.Read(fields, raft, facts.Choosable(), lot.KgPerCage, photoHint, out var read, correction) is { } invalid)
        {
            return invalid;
        }

        // A lot recorded from a plan line keeps to the lanes of that line (the raft never changes).
        if (lot.HarvestPlanLineId is { } planLineId && await harvestPlans.PlannedLanesOfLineAsync(planLineId, cancellationToken) is { } planned)
        {
            var outside = read!.Lanes.Where(l => !planned.LaneIds.Contains(l.Id)).Select(l => l.LaneNumber).Order().ToList();
            if (outside.Count > 0)
            {
                return AppError.Conflict(UserMessages.PlanLanesOutsidePlan(planned.PlanCode, raft.Code, outside), new Dictionary<string, object?> { ["field"] = HarvestLotFieldReader.LanesField });
            }
        }

        if (lineError is null && lines is not null)
        {
            lineError = await productLines.GuardAsync(lot, lines, cancellationToken);
        }

        if (lineError is not null)
        {
            return lineError;
        }

        if (lines is not null && HarvestProductMatch.Refusal(lot.Cycle, lines) is { } wrongProduct)
        {
            return wrongProduct;
        }

        var (crew, crewError) = await crews.ReadAsync(request.Crew, request.CrewUnreadable, cancellationToken);
        if (crewError is not null)
        {
            return crewError;
        }

        // The lot's own share is not counted against itself; a lane the correction leaves as it is keeps its share and is not judged again. A lane the lot no longer finishes loses the share the finish gave it
        // (what was left, so the lane's total became 100): it is back to what a lot with no share and no finish has.
        var shares = percents.ForHarvest(
            await percents.ReadAsync(lot.CycleId, cancellationToken), read!.Lanes, read.FinishedLaneIds, request.LanePercents, request.LanePercentsUnreadable,
            lot.Lanes.ToDictionary(l => l.LaneId, l => l.IsFinished && !read.FinishedLaneIds.Contains(l.LaneId) ? null : l.HarvestedPercent), lot.Id);
        if (!shares.IsSuccess)
        {
            return shares.Error!;
        }

        if (version is not null)
        {
            return version;
        }

        // A lane that reaches 100 harvested with this lot is finished, whether or not the form sent the mark; the lane states the correction would give are worked out with the new shares too, not the ones the rows still hold.
        var reached = percents.LanesReachingWhole(await percents.ReadAsync(lot.CycleId, cancellationToken), read.Lanes, shares.Value!, lot.Id);
        return new Checked(lot, raft, read with { Shares = shares.Value, FinishedLaneIds = read.FinishedLaneIds.Union(reached).ToHashSet() }, facts, kept, files, lines, crew, shares.Value!);
    }

    /// <summary>Changes the row as it is after the uploads. The cap on photos still holds, as the kept photos can only be the same ones.</summary>
    private async Task<Result<Applied>> ApplyAsync(Guid lotId, CorrectHarvestLotRequest request, HashSet<string> keep, IReadOnlyList<string> newKeys, CancellationToken cancellationToken)
    {
        // The new photos are already uploaded (newKeys): they count towards the 1 to 3 the lot ends with, as in the first look.
        var current = await CheckAsync(lotId, request, keep, [], cancellationToken, newKeys.Count);
        if (!current.IsSuccess)
        {
            return current.Error!;
        }

        var (lot, raft, fields, facts, kept, _, lines, crew, shares) = current.Value!;
        var everyBefore = facts.EveryHarvestedNow();
        var everyAfter = facts.EveryHarvestedWith(fields);
        var takesALaneBack = facts.CorrectionTakesALaneOutOfHarvested(fields);
        var before = HarvestLotAudit.Snapshot(lot, alwaysNameCrew: true);
        (lot.CageCount, lot.EstimatedKg) = (fields.CageCount, fields.EstimatedKg);
        HarvestLotCorrectionRows.ApplyLanes(lots, lot, fields, shares);
        if (lines is not null)
        {
            productLines.Replace(lot, lines);
        }

        var crewAdded = crew is null ? [] : crews.Apply(lot.Crew, crew, e => new HarvestRecordEmployee { LotId = lot.Id, EmployeeId = e.Id, Employee = e }).Added;

        var removedKeys = HarvestLotCorrectionRows.ApplyPhotos(lots, lot, kept, newKeys);
        var (changedBefore, changedAfter) = AuditDiff.Changed(before, HarvestLotAudit.Snapshot(lot, alwaysNameCrew: true));
        if (changedAfter is null)
        {
            return new Applied(lot, raft, removedKeys, false, everyAfter, crewAdded);
        }

        // Lanes and photos are rows of their own: a change of them only must still give the lot a new version.
        unitOfWork.MarkChanged(lot);
        unitOfWork.MarkChanged(lot.Cycle);
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.Corrected, lot, raft.ZoneId) with { Before = changedBefore, After = HarvestLotAudit.WithAffectedPublishedLot(changedAfter, lot), Reason = request.Reason!.Trim() });
        await RemindAsync(lot, raft, takesALaneBack, !everyBefore && everyAfter, cancellationToken);
        return new Applied(lot, raft, removedKeys, true, everyAfter, crewAdded);
    }

    /// <summary>
    /// HARVEST-01.2 at step 8 of a correction: the last seeded lane marked Harvested reminds, once while the lanes stay so. A correction that takes a lane out of Harvested re-arms it, also with a lane
    /// seeded later still Growing, as the earlier reminder is no longer true and BR-CYCLE-07 reminds when the last lane is marked. One act either re-arms or reminds, never both, so nobody is told twice for it.
    /// MSG-HARVEST-01 is not sent again, but this one is another notice.
    /// </summary>
    private async Task RemindAsync(HarvestLot lot, Raft raft, bool takesALaneBack, bool marksTheLastLane, CancellationToken cancellationToken)
    {
        if (takesALaneBack)
        {
            lot.Cycle.CloseRemindedAt = null;
        }
        else if (marksTheLastLane && lot.Cycle.CloseRemindedAt is null)
        {
            lot.Cycle.CloseRemindedAt = timeProvider.GetUtcNow();
            var recorder = currentUser.AccountId ?? throw new InvalidOperationException("A correction needs an authenticated caller.");
            await notifier.CloseReminderAsync(lot.Cycle, raft, recorder, cancellationToken);
        }
    }

    private async Task SaveAsync(IReadOnlyList<string> uploadedKeys, List<string> removedKeys, CancellationToken cancellationToken)
    {
        try
        {
            await fileSaver.SaveAsync(uploadedKeys, removedKeys, cancellationToken);
        }
        catch (DuplicateRecordException exception)
        {
            // A correction in the same moment took the slot or the lane: the same answer as when it changed the lot first (MSG06).
            throw new ConcurrencyConflictException(exception);
        }
    }
}
