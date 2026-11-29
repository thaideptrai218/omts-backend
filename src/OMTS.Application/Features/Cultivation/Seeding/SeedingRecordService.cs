using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Cultivation.Cycles;
using OMTS.Application.Features.Cultivation.Nursery;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.Files;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Cultivation.Seeding;

/// <summary>
/// CYCLE-02.0 record a seeding session, for a Zone Manager of the raft's zone and the Cooperative Owner, while the cycle is Open. It notifies nobody. The cycle row and the
/// receipt row of the seed lot are part of the save: of a parallel close, cancel, new start date, mark complete or other session, and of a parallel return, cancellation or
/// correction of the receipt, one answers MSG06 with nothing saved, so a return never passes what was seeded (GBR-04).
/// </summary>
public sealed class SeedingRecordService(
    ICultivationCycleRepository cycles,
    ISeedingRecordRepository records,
    INurseryBatchRepository nurseries,
    NurseryPoolAutoClose autoClose,
    IRaftRepository rafts,
    CycleWriteGuard writes,
    SeedingSessionReader reader,
    SeedingStockSync stockSync,
    SeedingViews views,
    LaneStateReader laneStates,
    LanePercentGuard percents,
    RecordPhotoStore photoStore,
    UploadedFileSaver fileSaver,
    ZoneAccessGuard zoneAccess,
    ResponsiblePersonService responsiblePeople,
    RecordCrewService crews,
    RecordCrewAssignmentService crewAssignments,
    WorkDayPlanGates planGates,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    /// <param name="photos">The on-site photos (owner decision of 12/11/2026): 1 to 3, else 400 on <c>Photos</c> and nothing is saved.</param>
    /// <param name="photosRequired">False only for the demo bootstrap, which records sessions without a camera; no request can send it.</param>
    public async Task<Result<SeedingRecordSaved>> RecordAsync(
        Guid cycleId, RecordSeedingRequest request, IReadOnlyList<IncomingFile> photos, CancellationToken cancellationToken, bool photosRequired = true)
    {
        var cycle = await cycles.GetForEditAsync(cycleId, cancellationToken);
        if (cycle is null)
        {
            return AppError.NotFound;
        }

        if (!await zoneAccess.AllowsAsync(PermissionFunctions.CultivationCycles, PermissionAction.Create, cycle.Raft.ZoneId, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (writes.Refusal(cycle) is { } refused)
        {
            return refused;
        }

        // A cycle that draws from a nursery batch (v2, 13/11/2026) seeds the lot of the batch, any quantity up to what is left in the pool of the batch (every cycle together), with no stock movement
        // (the pieces left the stock when the nursery started) and no plan percentages. The seeding of the cycle must not be marked complete.
        var fromNursery = cycle.NurseryBatchId is not null;
        var batch = fromNursery ? await nurseries.GetForPoolAsync(cycle.NurseryBatchId!.Value, cancellationToken) ?? throw new InvalidOperationException($"Nursery batch {cycle.NurseryBatchId} not found.") : null;
        if (fromNursery && cycle.SeedingCompletedOn is not null)
        {
            return NurseryRules.SeedingCompletedRefusal(cycle.Raft.Code);
        }

        // The session is recorded from a work-day plan of the raft that has its people; its crew is the crew of the plan.
        var (planned, planError) = await planGates.ForRecordAsync(request.WorkDayPlanId, WorkDayPlanKind.Seeding, cycle.Raft.ZoneId, cycle.RaftId, cancellationToken);
        if (planError is not null)
        {
            return planError;
        }

        // A plan that names its source batch is recorded only on the cycle that draws from that batch; the quantity the plan expects is the default of the session.
        if (planned is not null && WorkDayPlanGateRules.SourceBatchMismatch(planned.Plan, cycle.NurseryBatchId) is { } wrongBatch)
        {
            return wrongBatch;
        }

        var others = (await records.ListByCycleAsync(cycle.Id, cancellationToken)).Sum(r => r.Quantity);

        var input = new SeedingInput(request.SeedingDate, request.SeedLotId, request.LaneNumbers, WorkDayPlanGateRules.SessionQuantity(planned?.Plan, request.Quantity), batch?.SeedLotLine);
        var (fields, invalid) = await reader.ReadAsync(cycle, input, null, null, reasonRequired: false, cancellationToken);
        if (invalid is not null)
        {
            return invalid;
        }

        // With a plan the crew sent is ignored: the people of the plan worked on it.
        var (crew, crewError) = planned is null
            ? await crews.ReadAsync(request.Crew, request.CrewUnreadable, cancellationToken)
            : ((IReadOnlyList<Employee>?)planned.Crew, (AppError?)null);
        if (crewError is not null)
        {
            return crewError;
        }

        var (responsible, responsibleError) = await responsiblePeople.ReadAsync(cycle.Raft.ZoneId, request.ResponsibleAccountId ?? currentUser.AccountId, null, cancellationToken);
        if (responsibleError is not null)
        {
            return responsibleError;
        }

        var files = StepPhotoService.Read(photos, otherFilePart: request.OtherFilePart, minimum: photosRequired ? StepPhotoService.MinPhotos : 0);
        if (!files.IsSuccess)
        {
            return files.Error!;
        }

        var shares = percents.ForSeeding(
            await percents.ReadAsync(cycle.Id, cancellationToken), fields!.Lanes, request.LanePercents, request.LanePercentsUnreadable, new Dictionary<Guid, decimal>(), null);
        if (!shares.IsSuccess)
        {
            return shares.Error!;
        }

        string? overPlanReason = null;
        var overPlan = fromNursery
            ? NurseryRules.CheckPool(batch!, (await nurseries.SeededByBatchAsync([batch!.Id], null, cancellationToken)).GetValueOrDefault(batch.Id), fields!.Quantity)
            : SeedingPlanRules.Check(new SeedingPlanInput(cycle.ExpectedSeedQuantity, others, request.ConfirmOverPlan, request.OverPlanReason), fields!.Quantity, out overPlanReason);
        if (overPlan is not null)
        {
            return overPlan;
        }

        // A cycle with no product yet takes it from the seed of its first seeding.
        cycle.ProductId = CycleKindRules.ProductFromFirstSeeding(cycle.ProductId, fields!.Lot);
        var recorder = currentUser.AccountId ?? throw new InvalidOperationException("A seeding session needs an authenticated caller.");
        var record = new SeedingRecord
        {
            CycleId = cycle.Id,
            Cycle = cycle,
            SeedingDate = fields!.Date,
            SeedLotLineId = fields.Lot.Id,
            SeedLotLine = fields.Lot,
            Quantity = fields.Quantity,
            NurseryBatchId = cycle.NurseryBatchId,
            OverPlanReason = overPlanReason,
            RecordedByAccountId = recorder,
            ResponsibleAccountId = responsible,
            WorkDayPlanId = planned?.Plan.Id,
            Lanes = fields.Lanes.Select(l => new SeedingRecordLane { LaneId = l.Id, Lane = l, SeededPercent = shares.Value![l.Id] }).ToList(),
        };

        var uploaded = await photoStore.UploadAllAsync(FileCategories.SeedingPhotos, files.Value!, cancellationToken);
        if (!uploaded.IsSuccess)
        {
            return uploaded.Error!;
        }

        // A refusal or a failure from here to the save removes the uploads: no row will point to them.
        var posted = await photoStore.PrepareSaveAsync(uploaded.Value!, async () =>
        {
            if (!fromNursery && await stockSync.PostAsync(record, fields!, cycle.Raft, cancellationToken) is { } stockRefused)
            {
                return Result<bool>.Failure(stockRefused);
            }

            return Result<bool>.Success(true);
        });
        if (!posted.IsSuccess)
        {
            return posted.Error!;
        }

        SeedingPhotoRows.Add(records, record, uploaded.Value!);
        records.Add(record);
        var crewAdded = crew is null ? [] : crews.Apply(record.Crew, crew, e => new SeedingRecordEmployee { SeedingRecordId = record.Id, EmployeeId = e.Id, Employee = e }).Added;
        unitOfWork.MarkChanged(cycle);
        if (fromNursery)
        {
            // The pool of the batch is shared by every cycle: two sessions that each fit but not together conflict on the batch row (MSG06).
            unitOfWork.MarkChanged(batch!);
            // Owner rule of 18/11/2026: a record that uses the pool up closes the batch in the same save.
            await autoClose.SyncAsync(batch!.Id, record.Id, record.Quantity, cancellationToken);
        }
        else
        {
            unitOfWork.MarkChanged(fields.Lot.Receipt);
        }

        if (planned is not null)
        {
            planGates.Complete(planned.Plan, "Phiên thả giống đã được ghi nhận từ kế hoạch.");
        }

        audit.Record(SeedingValues.Entry(SeedingValues.Created, record) with { After = SeedingValues.Snapshot(record) });
        await fileSaver.SaveAsync(uploaded.Value!, [], cancellationToken);

        var raft = await rafts.GetForEditAsync(cycle.RaftId, cancellationToken) ?? cycle.Raft;
        var result = await views.SavedAsync(record, raft, laneStates, timeProvider.Today(), cancellationToken);
        // A separate step after the save: the session stays saved whatever the assignment does.
        return crewAdded.Count == 0 || planned is not null
            ? result
            : result with { CrewAssignment = await crewAssignments.AssignAsync(record.SeedingDate, cycle.Raft.ZoneId, cycle.RaftId, RecordCrewJobs.Seeding, crewAdded, cancellationToken) };
    }
}
