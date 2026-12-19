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
using OMTS.Application.Features.Audit.Models;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Labor;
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
    ICultivationCycleQuery cycleQuery,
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
    RecordCrewAttendance crewAttendance,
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
        return cycle is null ? AppError.NotFound : await RecordOnCycleAsync(cycle, false, request, photos, cancellationToken, photosRequired);
    }

    /// <summary>
    /// Records a session on a raft from its plan. The raft's open cycle takes it; a raft with no open cycle gets one in the same save, of the kind of oyster of the plan's source batch ("raft X farms kind Y from day Z"), starting
    /// on the work date of the plan. Needs the plan: its batch is the only source of the seed.
    /// </summary>
    public async Task<Result<SeedingRecordSaved>> RecordOnRaftAsync(Guid raftId, RecordSeedingRequest request, IReadOnlyList<IncomingFile> photos, CancellationToken cancellationToken)
    {
        var raft = await rafts.GetForEditAsync(raftId, cancellationToken);
        if (raft is null)
        {
            return AppError.NotFound;
        }

        if (!await zoneAccess.AllowsAsync(PermissionFunctions.CultivationCycles, PermissionAction.Create, raft.ZoneId, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (await cycleQuery.OpenCycleAsync(raft.Id, cancellationToken) is { } open)
        {
            return await RecordAsync(open.Id, request, photos, cancellationToken);
        }

        var (planned, planError) = await planGates.ForRecordAsync(request.WorkDayPlanId, WorkDayPlanKind.Seeding, raft.ZoneId, raft.Id, cancellationToken);
        if (planError is not null)
        {
            return planError;
        }

        if (planned?.Plan.SourceNurseryBatchId is not { } batchId)
        {
            return AppError.Invalid(WorkDayPlanGates.PlanField, "Cần kế hoạch thả giống có đợt ươm nguồn để mở vụ nuôi cho bè này.");
        }

        var batch = await nurseries.GetForPoolAsync(batchId, cancellationToken) ?? throw new InvalidOperationException($"Nursery batch {batchId} not found.");
        var (product, productError) = CultivationCycleService.ProductOfBatch(batch);
        if (productError is not null)
        {
            return productError;
        }

        var (startDate, dateError) = WorkDayPlanGateRules.LockedDate(planned.Plan, request.SeedingDate, timeProvider.Today());
        if (dateError is not null)
        {
            return dateError;
        }

        var previousClose = await cycles.LastCloseDateAsync(raft.Id, cancellationToken);
        if (previousClose is { } closed && startDate <= closed)
        {
            return AppError.Invalid(SeedingValues.DateField, $"Vụ nuôi trước của bè {raft.Code} đóng ngày {closed:dd/MM/yyyy}, ngày thả giống phải sau ngày đó.");
        }

        var cycle = new CultivationCycle { RaftId = raft.Id, Raft = raft, StartDate = startDate, ProductId = product!.Id, Product = product };
        cycles.Add(cycle);
        unitOfWork.MarkChanged(raft);
        audit.Record(new AuditEntry("CultivationCycle.Started", nameof(CultivationCycle))
        {
            RecordId = cycle.Id, RecordCode = raft.Code, ZoneId = raft.ZoneId, After = new { cycle.StartDate, Product = product.Name, FromSeedingPlan = planned.Plan.Code },
        });
        return await RecordOnCycleAsync(cycle, true, request, photos, cancellationToken, photosRequired: true);
    }

    private async Task<Result<SeedingRecordSaved>> RecordOnCycleAsync(
        CultivationCycle cycle, bool cycleIsNew, RecordSeedingRequest request, IReadOnlyList<IncomingFile> photos, CancellationToken cancellationToken, bool photosRequired)
    {
        if (!await zoneAccess.AllowsAsync(PermissionFunctions.CultivationCycles, PermissionAction.Create, cycle.Raft.ZoneId, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (writes.Refusal(cycle) is { } refused)
        {
            return refused;
        }

        // The session is recorded from a work-day plan of the raft that has its people; its crew is the crew of the plan.
        var (planned, planError) = await planGates.ForRecordAsync(request.WorkDayPlanId, WorkDayPlanKind.Seeding, cycle.Raft.ZoneId, cycle.RaftId, cancellationToken);
        if (planError is not null)
        {
            return planError;
        }

        // The seed comes from a nursery batch. A plan names it (the cycle farms a kind, not a batch, so any ready batch of the cycle's kind may seed it); a session with no plan, or a plan made before batches were named,
        // takes the batch a cycle started the old way was bound to, else the seed lot the form chose.
        var batch = await SourceBatchAsync(cycle, planned?.Plan, cancellationToken);
        if (batch is not null && planned?.Plan.SourceNurseryBatchId is not null && !cycleIsNew)
        {
            var (batchProductId, batchKind) = WorkDayPlanSeedingChecks.KindOf(batch);
            if (WorkDayPlanSeedingChecks.KindVerdict(cycle.Raft.Code, true, cycle.ProductId, cycle.Product?.Name, batch.Code, batchProductId, batchKind) is { } otherKind)
            {
                return WorkDayPlanStaffingService.Refused(otherKind.Text, otherKind.Code);
            }
        }

        var fromNursery = batch is not null;
        if (fromNursery && cycle.SeedingCompletedOn is not null)
        {
            return NurseryRules.SeedingCompletedRefusal(cycle.Raft.Code);
        }

        // From a plan the record takes the plan's seed, day and person in charge: what the form sends must match, what it leaves out is filled from the plan.
        var (seedingDate, responsibleAsked) = (request.SeedingDate, request.ResponsibleAccountId ?? currentUser.AccountId);
        if (planned is not null)
        {
            if (WorkDayPlanGateRules.LockedSeedLot(planned.Plan, batch?.SeedLotLineId, request.SeedLotId) is { } otherLot)
            {
                return otherLot;
            }

            var (planDate, dateError) = WorkDayPlanGateRules.LockedDate(planned.Plan, request.SeedingDate, timeProvider.Today());
            if (dateError is not null)
            {
                return dateError;
            }

            var (planResponsible, responsibleMismatch) = WorkDayPlanGateRules.LockedResponsible(planned.Plan, request.ResponsibleAccountId);
            if (responsibleMismatch is not null)
            {
                return responsibleMismatch;
            }

            (seedingDate, responsibleAsked) = (planDate, planResponsible);
        }

        var others = (await records.ListByCycleAsync(cycle.Id, cancellationToken)).Sum(r => r.Quantity);

        var input = new SeedingInput(seedingDate, request.SeedLotId, request.LaneNumbers, WorkDayPlanGateRules.SessionQuantity(planned?.Plan, request.Quantity), batch?.SeedLotLine);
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

        // The person in charge of a plan was chosen when the plan was made, so a record from it keeps that person without asking again.
        var (responsible, responsibleError) = planned is not null
            ? (responsibleAsked, (AppError?)null)
            : await responsiblePeople.ReadAsync(cycle.Raft.ZoneId, responsibleAsked, null, cancellationToken);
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
            NurseryBatchId = batch?.Id,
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
            // The work of the plan ends with the session, so its people still checked in on it are checked out on the same save.
            await crewAttendance.EndPlanShiftsAsync(
                planned.Plan, planned.Crew, new RecordRef(nameof(SeedingRecord), record.Id, planned.Plan.Code, cycle.Raft.ZoneId), cancellationToken);
        }

        audit.Record(SeedingValues.Entry(SeedingValues.Created, record) with { After = SeedingValues.Snapshot(record) });
        await fileSaver.SaveAsync(uploaded.Value!, [], cancellationToken);

        var raft = await rafts.GetForEditAsync(cycle.RaftId, cancellationToken) ?? cycle.Raft;
        var result = await views.SavedAsync(record, raft, laneStates, timeProvider.Today(), cancellationToken);
        // A separate step after the save: the session stays saved whatever the assignment does.
        result = result with { CycleStarted = cycleIsNew };
        return crewAdded.Count == 0 || planned is not null
            ? result
            : result with { CrewAssignment = await crewAssignments.AssignAsync(record.SeedingDate, cycle.Raft.ZoneId, cycle.RaftId, WorkDayPlanKind.Seeding, crewAdded, cancellationToken) };
    }

    /// <summary>
    /// The nursery batch a session takes its seed from: the source batch of its plan; with no plan (or a plan made before batches were named) the batch a cycle started the old way was bound to; else none, and the seed lot of
    /// the form is used. The batch comes tracked with its seed lot, as the pool of the batch is part of the save.
    /// </summary>
    private async Task<NurseryBatch?> SourceBatchAsync(CultivationCycle cycle, WorkDayPlan? plan, CancellationToken cancellationToken)
    {
        var id = plan?.SourceNurseryBatchId ?? cycle.NurseryBatchId;
        return id is { } batchId
            ? await nurseries.GetForPoolAsync(batchId, cancellationToken) ?? throw new InvalidOperationException($"Nursery batch {batchId} not found.")
            : null;
    }
}
