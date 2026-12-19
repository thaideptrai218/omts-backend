using System.Globalization;
using OMTS.Application.Common;
using OMTS.Application.Common.Constants;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Cultivation.Seeding;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.Files;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Cultivation.Nursery;

/// <summary>
/// NURSERY-01 start a nursery batch (ươm giống, decision of 12/11/2026), for a Zone Manager of the zone and the Cooperative Owner. The nursery is a zone, not a raft; the batch takes ONE seed lot, the
/// pieces leave the stock in the same save (a use issue, MSG-INPUT-01 409 with the balance when they are not on hand) and 1 to 3 photos are required. The photos are stored first: when one cannot be
/// uploaded, or the save is refused, nothing is kept and nobody is told. A Zone Manager's start notifies the Cooperative Owner. The receipt row of the lot is part of the save, so a parallel return or
/// cancellation of the receipt, or another batch or session that uses the lot at once, loses with MSG06.
/// </summary>
public sealed class NurseryBatchService(
    INurseryBatchRepository nurseries,
    IFarmingZoneRepository zones,
    SeedingSessionReader seedLots,
    NurseryStockSync stock,
    IDocumentNumberAllocator numbers,
    RecordPhotoStore photoStore,
    UploadedFileSaver fileSaver,
    NurseryBatchViews views,
    NurseryNotifier notifier,
    ResponsiblePersonService responsiblePeople,
    RecordCrewService crews,
    RecordCrewAssignmentService crewAssignments,
    WorkDayPlanGates planGates,
    RecordCrewAttendance crewAttendance,
    ZoneAccessGuard zoneAccess,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public async Task<Result<NurseryBatchSaved>> StartAsync(Guid zoneId, StartNurseryRequest request, IReadOnlyList<IncomingFile> photos, CancellationToken cancellationToken)
    {
        var zone = await zones.GetForEditAsync(zoneId, cancellationToken);
        if (zone is null)
        {
            return AppError.NotFound;
        }

        if (!await zoneAccess.AllowsAsync(PermissionFunctions.CultivationCycles, PermissionAction.Create, zone.Id, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (zone.StatusId != StatusIds.Usage.InUse)
        {
            return AppError.NotUsableChoice($"Farming zone {zone.Code}", "Discontinued", NurseryValues.ZoneField);
        }

        // The batch is started from a nursery work-day plan of the zone that has its people; its crew is the crew of the plan.
        var (planned, planError) = await planGates.ForRecordAsync(request.WorkDayPlanId, WorkDayPlanKind.Nursery, zone.Id, null, cancellationToken, NurseryPlanAction.Start);
        if (planError is not null)
        {
            return planError;
        }

        var today = timeProvider.Today();
        // A batch started from a plan takes the plan's seed lot and day and its person in charge: what the form sends must match, what it leaves out is filled from the plan. The quantity defaults to the plan's.
        var (lotId, quantityAsked, startAsked, responsibleAsked) = (request.SeedLotId, request.Quantity, request.StartDate, request.ResponsibleAccountId);
        if (planned is not null)
        {
            var plan = planned.Plan;
            if (WorkDayPlanGateRules.LockedSeedLot(plan, plan.SourceSeedLotLineId, request.SeedLotId) is { } otherLot)
            {
                return otherLot;
            }

            var (planDate, dateError) = WorkDayPlanGateRules.LockedDate(plan, request.StartDate, today);
            if (dateError is not null)
            {
                return dateError;
            }

            var (planResponsible, responsibleMismatch) = WorkDayPlanGateRules.LockedResponsible(plan, request.ResponsibleAccountId);
            if (responsibleMismatch is not null)
            {
                return responsibleMismatch;
            }

            (lotId, quantityAsked, startAsked, responsibleAsked) = (plan.SourceSeedLotLineId ?? request.SeedLotId, request.Quantity ?? plan.ExpectedQuantity, planDate, planResponsible);
        }

        var check = new FieldCheck();
        var lot = await seedLots.LotAsync(lotId, null, cancellationToken);
        check.Check(lot is not null, NurseryValues.SeedLotField);
        check.Check(NurseryRules.IsPieces(quantityAsked), NurseryValues.QuantityField);
        var start = startAsked ?? today;
        check.Check(start <= today && (lot is null || start >= lot.Receipt.ReceiptDate), NurseryValues.StartDateField);
        var note = check.Optional(request.Note, NurseryValues.NoteField, NurseryBatch.MaxNoteLength);
        if (!check.IsValid)
        {
            return check.ToError();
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
            : await responsiblePeople.ReadAsync(zone.Id, responsibleAsked ?? currentUser.AccountId, null, cancellationToken);
        if (responsibleError is not null)
        {
            return responsibleError;
        }

        var files = StepPhotoService.Read(photos, otherFilePart: request.OtherFilePart);
        if (!files.IsSuccess)
        {
            return files.Error!;
        }

        var quantity = quantityAsked!.Value;
        if (await stock.CheckOnHandAsync(lot!, quantity, 0m, cancellationToken) is { } notOnHand)
        {
            return notOnHand;
        }

        var actor = currentUser.AccountId ?? throw new InvalidOperationException("A nursery batch needs an authenticated caller.");
        var uploaded = await photoStore.UploadAllAsync(FileCategories.NurseryStartPhotos, files.Value!, cancellationToken);
        if (!uploaded.IsSuccess)
        {
            return uploaded.Error!;
        }

        var prepared = await photoStore.PrepareSaveAsync(uploaded.Value!, () => PrepareAsync(zone, lot!, quantity, start, note, responsible, crew, planned?.Plan, uploaded.Value!, actor, cancellationToken));
        if (!prepared.IsSuccess)
        {
            return prepared.Error!;
        }

        await fileSaver.SaveAsync(uploaded.Value!, [], cancellationToken);
        var saved = UserMessages.Saved("Nursery batch");
        var view = await views.ViewAsync(prepared.Value!, cancellationToken);
        // A separate step after the save: the batch stays saved whatever the assignment does.
        var assignment = crew is { Count: > 0 } && planned is null
            ? await crewAssignments.AssignAsync(prepared.Value!.StartDate, zone.Id, null, WorkDayPlanKind.Nursery, crew, cancellationToken)
            : null;
        return new NurseryBatchSaved(view, saved.Text, saved.Code, assignment);
    }

    private async Task<Result<NurseryBatch>> PrepareAsync(
        FarmingZone zone, PurchaseReceiptLine lot, decimal quantity, DateOnly start, string? note, Guid? responsible, IReadOnlyList<Employee>? crew, WorkDayPlan? plan, IReadOnlyList<string> keys, Guid actor,
        CancellationToken cancellationToken)
    {
        var number = await numbers.NextAsync(DocumentSequenceKeys.NurseryBatch, cancellationToken);
        var batch = new NurseryBatch
        {
            Code = $"{DocumentSequenceKeys.NurseryBatch}{number.ToString("000000", CultureInfo.InvariantCulture)}",
            ZoneId = zone.Id, Zone = zone, SeedLotLineId = lot.Id, SeedLotLine = lot, QuantityIn = quantity, StartDate = start, Note = note, ResponsibleAccountId = responsible, WorkDayPlanId = plan?.Id,
        };
        nurseries.Add(batch);
        if (crew is not null)
        {
            crews.Apply(batch.Crew, crew, e => new NurseryRecordEmployee { NurseryBatchId = batch.Id, EmployeeId = e.Id, Employee = e });
        }

        NurseryPhotoRows.Add(nurseries, batch, NurseryPhotoPhase.Start, keys);
        if (await stock.PostAsync(batch, lot, cancellationToken) is { } stockRefused)
        {
            return stockRefused;
        }

        unitOfWork.MarkChanged(lot.Receipt);
        if (plan is not null)
        {
            planGates.Complete(plan, "Lô ươm đã được tạo từ kế hoạch.");
            // The work of the plan ends with the batch, so its people still checked in on it are checked out on the same save.
            await crewAttendance.EndPlanShiftsAsync(plan, crew ?? [], new RecordRef(nameof(NurseryBatch), batch.Id, batch.Code, zone.Id), cancellationToken);
        }

        audit.Record(NurseryValues.Entry(NurseryValues.Created, batch) with { After = NurseryValues.Snapshot(batch) });
        await notifier.StartedAsync(batch, actor, cancellationToken);
        return batch;
    }
}
