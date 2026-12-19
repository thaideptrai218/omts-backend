using OMTS.Application.Features.Authorization;
using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Purchasing;
using OMTS.Application.Features.Purchasing.Receipts;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Enums;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Workforce;
using OMTS.Application.Common.Messages;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The work-day plans (Kế hoạch ngày làm). The Owner, and a Zone Manager in its own zones, make, change and cancel the nursery (one zone, optionally with the running batch), seeding (one raft) and other-job (one zone, optionally
/// one raft, with a job type of the catalogue that is not a field job) plans; a harvest plan is made
/// with its line of a harvest plan (<see cref="WorkDayPlanHarvestLink"/>) and only the Owner changes its number of people, note and time. A plan has one day and one place; the people on it follow it when its day or place changes and
/// go when it is cancelled (<see cref="WorkDayPlanStaffingService"/>). Reads follow the zones of the caller and of the header zone filter.
/// </summary>
public sealed class WorkDayPlanCrudService(
    IWorkDayPlanRepository plans,
    IPurchaseRequestRepository purchases,
    IRaftRepository rafts,
    IFarmingZoneRepository zones,
    INurseryBatchRepository batches,
    IJobTypeRepository jobTypes,
    IWorkShiftRepository workShifts,
    IAccountRepository accounts,
    WorkDayPlanAccess access,
    WorkDayPlanViews views,
    WorkDayPlanCodeService codes,
    WorkDayPlanStaffingService staffing,
    WorkDayPlanSettler settler,
    WorkDayPlanNotifier notifier,
    WorkDayPlanSeedingChecks seedingChecks,
    WorkDayPlanNurseryChecks nurseryChecks,
    RecordCrewAttendance crewAttendance,
    RowVersionGuard rowVersions,
    ICurrentUser user,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private const string RecordType = nameof(WorkDayPlan);
    private const int MaxDays = 62;

    // ---- Reading ----

    public async Task<Result<IReadOnlyList<WorkDayPlanItem>>> ListAsync(WorkDayPlanListQuery query, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !WorkDayPlanAccess.MayRead(who))
        {
            return AppError.Forbidden;
        }

        if (query.From == default || query.To < query.From || query.To.DayNumber - query.From.DayNumber >= MaxDays)
        {
            return AppError.Invalid("Period");
        }

        return await ReadAsync(who, query.From, query.To, query.ZoneIds, query.Kind, query.Status, cancellationToken);
    }

    /// <summary>The plans of one day the caller may staff and that are not over: the plans to invite someone into.</summary>
    public async Task<Result<IReadOnlyList<WorkDayPlanItem>>> DayOptionsAsync(WorkDayPlanDayQuery query, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !WorkDayPlanAccess.MayReadDay(who))
        {
            return AppError.Forbidden;
        }

        if (query.Date == default)
        {
            return AppError.Invalid("Date");
        }

        var all = await ReadAsync(who, query.Date, query.Date, query.ZoneIds, null, null, cancellationToken);
        // The Accountant reads the plans of the day that are not over, though it cannot staff them.
        var reader = WorkDayPlanAccess.ReadsAsAccountant(who);
        return all.IsSuccess
            ? Result<IReadOnlyList<WorkDayPlanItem>>.Success(all.Value!.Where(p => p.Allowed.CanStaff || reader && WorkDayPlanRules.Open(p.Status)).ToList())
            : all.Error!;
    }

    public async Task<Result<WorkDayPlanItem>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !WorkDayPlanAccess.MayRead(who))
        {
            return AppError.Forbidden;
        }

        var plan = await plans.GetForEditAsync(id, cancellationToken);
        return plan is null || !WorkDayPlanAccess.MaySee(who, plan) ? AppError.NotFound : await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>The people who can be in charge of a plan in the zone (the caller; for the Owner also the Zone Managers of the zone).</summary>
    public async Task<Result<IReadOnlyList<WorkDayPlanResponsible>>> ResponsiblesAsync(Guid zoneId, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, zoneId))
        {
            return AppError.Forbidden;
        }

        return Result<IReadOnlyList<WorkDayPlanResponsible>>.Success(await access.ResponsiblesAsync(who, zoneId, cancellationToken));
    }

    /// <summary>The rafts of the zone a Seeding plan can be made for (each with <c>canSeed</c> and the reason when not) and whether the zone has seed lots: the same rules the seeding session and the create of a Seeding plan use.</summary>
    public async Task<Result<WorkDayPlanSeedingOptions>> SeedingOptionsAsync(WorkDayPlanSeedingOptionsQuery query, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, query.ZoneId))
        {
            return AppError.Forbidden;
        }

        var zone = (await zones.GetByIdsAsync([query.ZoneId], cancellationToken)).FirstOrDefault();
        return zone is null || zone.StatusId != StatusIds.Usage.InUse ? AppError.NotFound : await seedingChecks.OptionsAsync(query.ZoneId, query.Date, query.PlanId, cancellationToken);
    }

    /// <summary>The seed lots in stock a nursery Start plan in the zone can take from, each with what is on hand and what the other open Start plans already expect from it.</summary>
    public async Task<Result<IReadOnlyList<WorkDayPlanSeedLotOption>>> SeedLotOptionsAsync(WorkDayPlanSeedLotOptionsQuery query, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, query.ZoneId))
        {
            return AppError.Forbidden;
        }

        var zone = (await zones.GetByIdsAsync([query.ZoneId], cancellationToken)).FirstOrDefault();
        return zone is null || zone.StatusId != StatusIds.Usage.InUse
            ? AppError.NotFound
            : Result<IReadOnlyList<WorkDayPlanSeedLotOption>>.Success(await nurseryChecks.OptionsAsync(query.PlanId, cancellationToken));
    }

    /// <summary>The job types a plan of kind Other can use: In Use and not one of the three field jobs, by name.</summary>
    public async Task<Result<IReadOnlyList<WorkDayPlanJobTypeRef>>> OtherJobOptionsAsync(CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !who.IsCooperativeOwner && who.PermittedZonesFor(PermissionFunctions.WorkAssignments, PermissionAction.Create).IsEmpty)
        {
            return AppError.Forbidden;
        }

        var list = (await jobTypes.ListInUseAsync(cancellationToken))
            .Where(j => WorkDayPlanRules.UsableForOther(j))
            .OrderBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(j => new WorkDayPlanJobTypeRef(j.Id, j.Name))
            .ToList();
        return Result<IReadOnlyList<WorkDayPlanJobTypeRef>>.Success(list);
    }

    /// <summary>The job type that pays the people of each kind of field plan (Harvest, Nursery, Seeding), with its pay of one công when the caller may read pay rates; a kind with no job type In Use is left out.</summary>
    public async Task<Result<IReadOnlyList<WorkDayFieldJobOption>>> FieldJobOptionsAsync(CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null || !who.IsCooperativeOwner && who.PermittedZonesFor(PermissionFunctions.WorkAssignments, PermissionAction.Create).IsEmpty)
        {
            return AppError.Forbidden;
        }

        var readsRates = who.Allows(PermissionFunctions.PayRules, PermissionAction.View, PermissionScope.AnyZone, null);
        var today = timeProvider.Today();
        var list = new List<WorkDayFieldJobOption>();
        foreach (var kind in new[] { WorkDayPlanKind.Harvest, WorkDayPlanKind.Nursery, WorkDayPlanKind.Seeding })
        {
            if (await jobTypes.FindInUseByPlanKindAsync(kind, null, cancellationToken) is not { } held || await jobTypes.GetForEditAsync(held.Id, cancellationToken) is not { } job)
            {
                continue;
            }

            list.Add(new WorkDayFieldJobOption(kind, job.Id, job.Name, readsRates ? ShiftRate.EffectiveOn(job.ShiftRates, today)?.Amount : null));
        }

        return Result<IReadOnlyList<WorkDayFieldJobOption>>.Success(list);
    }

    private async Task<Result<IReadOnlyList<WorkDayPlanItem>>> ReadAsync(
        AccountAccess who, DateOnly from, DateOnly to, Guid[]? zoneIds, WorkDayPlanKind? kind, WorkDayPlanStatus? status, CancellationToken cancellationToken)
    {
        var chosen = PermittedZones.Choose(null, zoneIds);
        if (!chosen.IsSuccess)
        {
            return chosen.Error!;
        }

        var permitted = WorkDayPlanAccess.ReadsAsAccountant(who) ? PermittedZones.Everywhere : who.PermittedZonesFor(PermissionFunctions.WorkAssignments, PermissionAction.View);
        var narrowed = permitted.Narrow(chosen.Value);
        if (narrowed.IsEmpty)
        {
            return Result<IReadOnlyList<WorkDayPlanItem>>.Success([]);
        }

        var found = await plans.ListAsync(new WorkDayPlanFilter(from, to, narrowed.ZoneIds, kind, status), cancellationToken);
        return Result<IReadOnlyList<WorkDayPlanItem>>.Success(await views.ListAsync(found.Where(p => WorkDayPlanAccess.MaySee(who, p)).ToList(), cancellationToken));
    }

    // ---- Making and changing ----

    /// <summary>
    /// A nursery or seeding plan, or a harvest plan for a purchase request (owner decision of 29/11/2026: the Owner plans the harvest of a request on a raft before accepting it;
    /// one plan per request, while the request waits for its answer, on a day not after its pickup). 400 MSG-GEN-01 naming the wrong field; 403 for a caller who may not create
    /// work assignments in the zone, and for a harvest plan made by another than the Owner; 409 MSG-GEN-02 for a code another plan has, for a second plan of a request, and for a
    /// harvest plan without a request (it comes from a line of a harvest plan). A repeated <c>clientOperationId</c> answers the plan already made.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> CreateAsync(SaveWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null)
        {
            return AppError.Forbidden;
        }

        if (request.Kind == WorkDayPlanKind.Harvest && request.PurchaseRequestId is null)
        {
            return WorkDayPlanStaffingService.Refused("Kế hoạch ngày làm thu hoạch được tạo cho một yêu cầu mua, hoặc cùng dòng của kế hoạch thu hoạch (KHT).", "HARVEST_FROM_PLAN");
        }

        var invalid = new List<string>();
        if (request.Kind is not (WorkDayPlanKind.Nursery or WorkDayPlanKind.Seeding or WorkDayPlanKind.Harvest or WorkDayPlanKind.Other))
        {
            invalid.Add("Kind");
        }

        // A Nursery plan says what it does; the other kinds have no action.
        if (request.Kind == WorkDayPlanKind.Nursery && request.NurseryAction is null || request.Kind != WorkDayPlanKind.Nursery && request.NurseryAction is not null)
        {
            invalid.Add(WorkDayPlanNurseryChecks.NurseryActionField);
        }

        var purchase = request.PurchaseRequestId is { } purchaseId ? await purchases.GetAsync(purchaseId, cancellationToken) : null;
        if (request.PurchaseRequestId is not null)
        {
            // Purchase requests are the Owner's alone, and only a harvest is planned for one.
            if (request.Kind != WorkDayPlanKind.Harvest || purchase is null)
            {
                invalid.Add("Purchase request");
            }
            else if (!who.IsCooperativeOwner)
            {
                return AppError.Forbidden;
            }
            else if (!PurchaseRequestRules.AllowsHarvestPlan(purchase.StatusId))
            {
                return AppError.Invalid("Purchase request", "The request is not waiting for its answer.");
            }
            else if (await plans.HarvestForPurchaseAsync(purchase.Id, cancellationToken) is { } planned)
            {
                return AppError.AlreadyExists("Work plan", planned.Id);
            }
            else if (request.WorkDate is { } day && day > PurchaseRequestRules.LastHarvestDay(purchase))
            {
                invalid.Add("Work date");
            }
        }

        var place = request.Kind is null ? null : await PlaceAsync(request.Kind.Value, request.NurseryAction, request.RaftId, request.ZoneId, request.NurseryBatchId, invalid, cancellationToken);
        var jobType = await OtherJobAsync(request.Kind, request.JobTypeId, invalid, cancellationToken);
        var date = request.WorkDate;
        if (date is null || date.Value < timeProvider.Today())
        {
            invalid.Add("Work date");
        }

        invalid.AddRange(CommonInvalid(request, date));
        if (request.Kind is { } madeKind)
        {
            invalid.AddRange(SourceInvalid(madeKind, request.NurseryAction, request, optional: false));
        }

        if (invalid.Count > 0 || place is null)
        {
            return AppError.InvalidFields(invalid.Distinct().ToList());
        }

        if (!who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, place.ZoneId))
        {
            return AppError.Forbidden;
        }

        var shift = await WorkShiftAsync(request.WorkShiftId, place.ZoneId, null, cancellationToken);
        if (shift.Invalid)
        {
            return AppError.InvalidFields(["Work shift"]);
        }

        // A new plan says when its work starts and ends (a work shift gives both): the công of its people and the plans they can also take that day are read from the two times.
        var noTimes = MissingTimes(request, shift.Shift);
        if (noTimes.Count > 0)
        {
            return AppError.InvalidFields(noTimes);
        }

        // A plan of a field kind stores the job type In Use that holds the kind; the plan made for a purchase request keeps none, as the older staffing plans of a request are told apart by having one.
        if (request.Kind is { } madeFor && madeFor != WorkDayPlanKind.Other && purchase is null)
        {
            jobType = await jobTypes.FindInUseByPlanKindAsync(madeFor, null, cancellationToken);
            if (jobType is null)
            {
                return JobTypeMissing(madeFor);
            }
        }

        var operationId = request.ClientOperationId is { } op && op != Guid.Empty ? op : Guid.NewGuid();
        if (request.ClientOperationId is not null && await plans.FindOperationForEditAsync(who.AccountId, operationId, cancellationToken) is { } made)
        {
            return await views.DetailAsync(made, cancellationToken);
        }

        Domain.Entities.Cultivation.NurseryBatch? source = null;
        if (request.Kind == WorkDayPlanKind.Seeding)
        {
            var (batch, batchError) = await seedingChecks.SourceBatchAsync(place.ZoneId, request.SourceNurseryBatchId!.Value, request.ExpectedQuantity!.Value, null, cancellationToken);
            if (batchError is not null)
            {
                return batchError;
            }

            source = batch;
            if (await seedingChecks.KindRefusalAsync(place.Raft!, batch!, cancellationToken) is { } otherKind)
            {
                return otherKind;
            }

            if (await seedingChecks.RefusalAsync(place.Raft!, date, cancellationToken) is { } cannotSeed)
            {
                return cannotSeed;
            }
        }

        PurchaseReceiptLine? sourceLot = null;
        if (request.Kind == WorkDayPlanKind.Nursery && request.NurseryAction == NurseryPlanAction.Start)
        {
            var (lot, lotError) = await nurseryChecks.SourceSeedLotAsync(request.SourceSeedLotId!.Value, request.ExpectedQuantity!.Value, null, cancellationToken);
            if (lotError is not null)
            {
                return lotError;
            }

            sourceLot = lot;
        }

        var responsible = await ResponsibleAsync(who, request.ResponsibleAccountId, place.ZoneId, cancellationToken);
        if (responsible is null)
        {
            return AppError.Invalid("Plan responsible");
        }

        if (request.Code is { } typed && !string.IsNullOrWhiteSpace(typed) && DocumentCodes.Typed(typed) is null)
        {
            return AppError.InvalidFields(["Code"]);
        }

        var (code, codeError) = await codes.ForNewAsync(request.Code, cancellationToken);
        if (codeError is not null)
        {
            return codeError;
        }

        var plan = new WorkDayPlan
        {
            Code = code!,
            Kind = request.Kind!.Value,
            Status = WorkDayPlanStatus.Staffing,
            WorkDate = date!.Value,
            StartsAt = request.StartsAt?.ToOffset(BusinessClock.UtcOffset) ?? WorkShiftRules.StartOf(shift.Shift, date!.Value),
            ExpectedEndAt = request.ExpectedEndAt?.ToOffset(BusinessClock.UtcOffset) ?? WorkShiftRules.EndOf(shift.Shift, date!.Value),
            WorkShiftId = shift.Shift?.Id,
            WorkShift = shift.Shift,
            ZoneId = place.ZoneId,
            Zone = place.Zone,
            RaftId = place.Raft?.Id,
            Raft = place.Raft,
            NurseryBatchId = place.Batch?.Id,
            NurseryBatch = place.Batch,
            NurseryAction = request.NurseryAction,
            SourceNurseryBatchId = source?.Id,
            SourceNurseryBatch = source,
            SourceSeedLotLineId = sourceLot?.Id,
            SourceSeedLotLine = sourceLot,
            ExpectedQuantity = source is null && sourceLot is null ? null : request.ExpectedQuantity,
            JobTypeId = jobType?.Id,
            JobType = jobType,
            PurchaseRequestId = purchase?.Id,
            PurchaseRequest = purchase,
            CreatorAccountId = who.AccountId,
            CreatorAccount = (await accounts.GetByIdAsync(who.AccountId, cancellationToken))!,
            ResponsibleAccountId = responsible.Id,
            ResponsibleAccount = responsible,
            RequiredPeople = request.RequiredPeople!.Value,
            Note = request.Note?.Trim() is { Length: > 0 } note ? note : null,
            ClientOperationId = operationId,
        };
        plans.Add(plan);
        audit.Record(new AuditEntry("WorkDayPlan.Created", RecordType)
        {
            RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, After = Snapshot(plan),
        });
        if (await SaveAsync(plan, cancellationToken) is { } error)
        {
            return error;
        }

        return await views.DetailAsync((await plans.GetForEditAsync(plan.Id, cancellationToken))!, cancellationToken);
    }

    /// <summary>
    /// Changes a plan that is not over. A nursery or seeding plan changes its code, day, times, place, person in charge, number of people and note; the people on it follow the new day and place (409 when one checked in, has other
    /// work that day or the day is locked). A harvest plan changes only <c>expectedEndAt</c>, the person in charge, <c>requiredPeople</c> and <c>note</c>, and only for the Owner: its day and raft follow its line.
    /// </summary>
    public Task<Result<WorkDayPlanItem>> UpdateAsync(Guid id, SaveWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => UpdateCoreAsync(id, request, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<WorkDayPlanItem>> UpdateCoreAsync(Guid id, SaveWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        var plan = who is null ? null : await plans.GetForEditAsync(id, cancellationToken);
        if (plan is null || !WorkDayPlanAccess.MaySee(who!, plan))
        {
            return AppError.NotFound;
        }

        if (!WorkDayPlanAccess.MayEdit(who!, plan))
        {
            return AppError.Forbidden;
        }

        if (!WorkDayPlanRules.Open(plan.Status))
        {
            return WorkDayPlanStaffingService.Refused(
                $"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể sửa.", "PLAN_CLOSED");
        }

        if (await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } stale)
        {
            return stale;
        }

        if (request.Kind is { } kind && kind != plan.Kind)
        {
            return AppError.InvalidFields(["Kind"]);
        }

        // The day and raft of a plan of a line of a harvest plan follow the line; a harvest plan made for a purchase request changes like a seeding plan.
        var harvest = plan.HarvestPlanLineId is not null;
        var invalid = new List<string>();
        var date = harvest ? plan.WorkDate : request.WorkDate;
        var action = WorkDayPlanRules.ActionOf(plan);
        if (!harvest && request.NurseryAction is { } sentAction && sentAction != action || request.NurseryAction is not null && plan.Kind != WorkDayPlanKind.Nursery)
        {
            invalid.Add(WorkDayPlanNurseryChecks.NurseryActionField);
        }

        var place = harvest ? null : await PlaceAsync(plan.Kind, action, request.RaftId, request.ZoneId, request.NurseryBatchId, invalid, cancellationToken);
        var jobType = plan.Kind == WorkDayPlanKind.Other
            ? await OtherJobAsync(plan.Kind, request.JobTypeId ?? plan.JobTypeId, invalid, cancellationToken, plan.JobTypeId)
            : await OtherJobAsync(plan.Kind, request.JobTypeId, invalid, cancellationToken);
        // A plan that started keeps its day and place: the people on it checked in there.
        var started = plan.Status == WorkDayPlanStatus.InProgress;
        if (!harvest && (date is null || date.Value < timeProvider.Today() && date.Value != plan.WorkDate))
        {
            invalid.Add("Work date");
        }

        invalid.AddRange(CommonInvalid(request, date));
        // A Seeding plan made before the source batch existed may stay without it; once it has one, both stay required.
        var sourceOptional = plan.Kind == WorkDayPlanKind.Seeding && plan.SourceNurseryBatchId is null || action == NurseryPlanAction.Start && plan.SourceSeedLotLineId is null;
        if (!harvest)
        {
            invalid.AddRange(SourceInvalid(plan.Kind, action, request, sourceOptional));
        }

        // A time once set is changed, not cleared; a plan made before the times were required may stay without them, and so may the plan of a line of a harvest plan.
        if (!harvest && request.WorkShiftId is null)
        {
            if (plan.StartsAt is not null && request.StartsAt is null)
            {
                invalid.Add("Starts at");
            }

            if (plan.ExpectedEndAt is not null && request.ExpectedEndAt is null)
            {
                invalid.Add("Expected end at");
            }
        }

        if (invalid.Count > 0 || !harvest && place is null)
        {
            return AppError.InvalidFields(invalid.Distinct().ToList());
        }

        if (!harvest && !who!.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Edit, PermissionScope.ZoneScoped, place!.ZoneId))
        {
            return AppError.Forbidden;
        }

        // A plan moved to another raft is checked like a new one; a plan kept on its raft is not, so its note or people can still be changed after the lanes were seeded.
        if (plan.Kind == WorkDayPlanKind.Seeding && place!.Raft is { } newRaft && newRaft.Id != plan.RaftId && await seedingChecks.RefusalAsync(newRaft, date, cancellationToken) is { } cannotSeed)
        {
            return cannotSeed;
        }

        // The batch is checked again only when the batch, the quantity or the zone changes, and the batch against the open cycle of the raft only when the batch, the raft or the zone changes: a plan kept as it is
        // can still change its note or people after the batch was used by others.
        Domain.Entities.Cultivation.NurseryBatch? source = null;
        var sourceChanged = false;
        if (plan.Kind == WorkDayPlanKind.Seeding && request.SourceNurseryBatchId is { } sourceId)
        {
            var zoneChanged = place!.ZoneId != plan.ZoneId;
            var batchChanged = sourceId != plan.SourceNurseryBatchId;
            sourceChanged = batchChanged || request.ExpectedQuantity != plan.ExpectedQuantity || zoneChanged;
            var cycleCheck = batchChanged || zoneChanged || place.Raft?.Id != plan.RaftId;
            if (sourceChanged)
            {
                var (batch, batchError) = await seedingChecks.SourceBatchAsync(place.ZoneId, sourceId, request.ExpectedQuantity!.Value, plan.Id, cancellationToken);
                if (batchError is not null)
                {
                    return batchError;
                }

                source = batch;
            }

            // A plan kept on its batch is asked about its cycle again only because its raft or zone moved.
            if (cycleCheck && (source ?? plan.SourceNurseryBatch) is { } checkedBatch && await seedingChecks.KindRefusalAsync(place.Raft!, checkedBatch, cancellationToken) is { } otherKind)
            {
                return otherKind;
            }
        }

        // The seed lot of a Start plan is checked again only when the lot, the quantity or the zone changes.
        PurchaseReceiptLine? sourceLot = null;
        var lotChanged = false;
        if (action == NurseryPlanAction.Start && request.SourceSeedLotId is { } lotId)
        {
            lotChanged = lotId != plan.SourceSeedLotLineId || request.ExpectedQuantity != plan.ExpectedQuantity;
            if (lotChanged)
            {
                var (lot, lotError) = await nurseryChecks.SourceSeedLotAsync(lotId, request.ExpectedQuantity!.Value, plan.Id, cancellationToken);
                if (lotError is not null)
                {
                    return lotError;
                }

                sourceLot = lot;
            }
        }

        var responsible = request.ResponsibleAccountId is null || request.ResponsibleAccountId == plan.ResponsibleAccountId
            ? plan.ResponsibleAccount
            : await ResponsibleAsync(who!, request.ResponsibleAccountId, plan.ZoneId, cancellationToken);
        if (responsible is null)
        {
            return AppError.Invalid("Plan responsible");
        }

        if (request.Code is { } typed && !string.IsNullOrWhiteSpace(typed) && DocumentCodes.Typed(typed) is null)
        {
            return AppError.InvalidFields(["Code"]);
        }

        var (code, codeError) = await codes.ForEditAsync(request.Code, plan.Id, plan.Code, cancellationToken);
        if (codeError is not null)
        {
            return codeError;
        }

        // The people of a plan are paid at the rate of its job type: once they are on it the job type stays.
        if (jobType is not null && jobType.Id != plan.JobTypeId && plan.Members.Any(m => m.WorkAssignmentId is not null))
        {
            return WorkDayPlanStaffingService.Refused($"Kế hoạch {plan.Code} đã có người làm nên không thể đổi loại công việc.", "PLAN_HAS_CREW");
        }

        var shiftChoice = await WorkShiftAsync(request.WorkShiftId, plan.ZoneId, plan.WorkShiftId, cancellationToken);
        if (shiftChoice.Invalid)
        {
            return AppError.InvalidFields(["Work shift"]);
        }

        var before = Snapshot(plan);
        var timeAndPlaceBefore = (plan.WorkDate, plan.StartsAt, plan.ExpectedEndAt, plan.ZoneId, plan.RaftId);
        if (jobType is not null)
        {
            (plan.JobTypeId, plan.JobType) = (jobType.Id, jobType);
        }

        if (!harvest)
        {
            var target = place!;
            var newDate = date!.Value;
            var moved = newDate != plan.WorkDate || target.ZoneId != plan.ZoneId || target.Raft?.Id != plan.RaftId;
            if (moved && started)
            {
                return WorkDayPlanStaffingService.Refused($"Kế hoạch {plan.Code} đang làm nên không thể đổi ngày hoặc nơi làm.", "PLAN_STARTED");
            }

            // The people on the plan follow the new day, time and place, and must not meet another plan of theirs at the new time.
            var newStart = request.StartsAt?.ToOffset(BusinessClock.UtcOffset) ?? WorkShiftRules.StartOf(shiftChoice.Shift, newDate);
            var newEnd = request.ExpectedEndAt?.ToOffset(BusinessClock.UtcOffset) ?? WorkShiftRules.EndOf(shiftChoice.Shift, newDate);
            if (await staffing.FollowPlaceAsync(plan, newDate, newStart, newEnd, target.ZoneId, target.Raft?.Id, cancellationToken) is { } refused)
            {
                return refused;
            }

            plan.WorkDate = newDate;
            (plan.ZoneId, plan.Zone) = (target.ZoneId, target.Zone);
            (plan.RaftId, plan.Raft) = (target.Raft?.Id, target.Raft);
            (plan.NurseryBatchId, plan.NurseryBatch) = (target.Batch?.Id, target.Batch);
            plan.StartsAt = request.StartsAt?.ToOffset(BusinessClock.UtcOffset) ?? WorkShiftRules.StartOf(shiftChoice.Shift, newDate);
            if (plan.Kind == WorkDayPlanKind.Seeding && sourceChanged)
            {
                (plan.SourceNurseryBatchId, plan.SourceNurseryBatch) = (source!.Id, source);
                plan.ExpectedQuantity = request.ExpectedQuantity;
            }

            if (action == NurseryPlanAction.Start && lotChanged)
            {
                (plan.SourceSeedLotLineId, plan.SourceSeedLotLine) = (sourceLot!.Id, sourceLot);
                plan.ExpectedQuantity = request.ExpectedQuantity;
            }

            // A plan made before the action existed takes the action it reads as, so the data and the rule agree.
            plan.NurseryAction ??= action;
        }

        plan.Code = code;
        plan.ExpectedEndAt = request.ExpectedEndAt?.ToOffset(BusinessClock.UtcOffset) ?? WorkShiftRules.EndOf(shiftChoice.Shift, plan.WorkDate);
        (plan.WorkShiftId, plan.WorkShift) = (shiftChoice.Shift?.Id, shiftChoice.Shift);
        (plan.ResponsibleAccountId, plan.ResponsibleAccount) = (responsible.Id, responsible);
        plan.Note = request.Note?.Trim() is { Length: > 0 } note ? note : null;
        plan.RequiredPeople = request.RequiredPeople!.Value;
        var (changedBefore, changedAfter) = AuditDiff.Changed(before, Snapshot(plan));
        if (changedAfter is not null)
        {
            audit.Record(new AuditEntry("WorkDayPlan.Updated", RecordType)
            {
                RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = changedBefore, After = changedAfter,
            });
        }

        await settler.SettleAsync(plan, cancellationToken);
        // The people on the plan (a locked plan included) are told when the day, the time or the place changed.
        if (timeAndPlaceBefore != (plan.WorkDate, plan.StartsAt, plan.ExpectedEndAt, plan.ZoneId, plan.RaftId))
        {
            await staffing.PlanChangedAsync(plan, cancellationToken);
        }

        if (await SaveAsync(plan, cancellationToken) is { } error)
        {
            return error;
        }

        return await views.DetailAsync((await plans.GetForEditAsync(plan.Id, cancellationToken))!, cancellationToken);
    }

    /// <summary>Cancels a nursery or seeding plan that is not over: the assignments of its people are removed unless they checked in. 409 for a harvest plan (it is cancelled with its line).</summary>
    public Task<Result<WorkDayPlanItem>> CancelAsync(Guid id, CancelWorkDayPlanRequest request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => CancelCoreAsync(id, request, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<WorkDayPlanItem>> CancelCoreAsync(Guid id, CancelWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        var plan = who is null ? null : await plans.GetForEditAsync(id, cancellationToken);
        if (plan is null || !WorkDayPlanAccess.MaySee(who!, plan))
        {
            return AppError.NotFound;
        }

        if (plan.HarvestPlanLineId is not null && who!.IsCooperativeOwner)
        {
            return WorkDayPlanStaffingService.Refused($"Kế hoạch {plan.Code} được hủy cùng dòng của kế hoạch thu hoạch.", "HARVEST_FROM_PLAN");
        }

        if (!WorkDayPlanAccess.MayCancel(who!, plan))
        {
            return AppError.Forbidden;
        }

        var reason = request.Reason?.Trim();
        if (reason is { Length: > WorkDayPlanRules.MaxReasonLength })
        {
            return AppError.InvalidFields(["Reason"]);
        }

        if (!WorkDayPlanRules.Open(plan.Status))
        {
            return WorkDayPlanStaffingService.Refused(
                $"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể hủy.", "PLAN_CLOSED");
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } stale)
        {
            return stale;
        }

        await staffing.ReleaseAssignmentsAsync(plan, cancellationToken);
        Cancel(plan, string.IsNullOrEmpty(reason) ? null : reason);
        await notifier.CancelledAsync(plan, user.AccountId, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>
    /// "Hoàn thành": a nursery or seeding plan that is Ready or running, on its day or after, whose work is done without a record. 409 for a plan that is not Ready or running or whose day has not come; a harvest plan is
    /// completed with its line.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> CompleteAsync(Guid id, CompleteWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        var plan = who is null ? null : await plans.GetForEditAsync(id, cancellationToken);
        if (plan is null || !WorkDayPlanAccess.MaySee(who!, plan))
        {
            return AppError.NotFound;
        }

        if (!WorkDayPlanAccess.MayStaff(who!, plan))
        {
            return AppError.Forbidden;
        }

        // Only the care of a running nursery batch has no record to complete it; every other plan completes when its record is saved, and work that did not happen is cancelled with a reason.
        if (WorkDayPlanGateRules.ManualCompleteRefusal(plan) is { } recordRequired)
        {
            return recordRequired;
        }

        if (plan.Status is not (WorkDayPlanStatus.Ready or WorkDayPlanStatus.Locked or WorkDayPlanStatus.InProgress) || plan.WorkDate > timeProvider.Today())
        {
            return WorkDayPlanStaffingService.Refused(
                $"Kế hoạch {plan.Code} ({WorkDayPlanRules.StatusName(plan.Status)}) chưa thể hoàn thành: cần đủ người hoặc đã chốt lịch, và đã đến ngày làm.", "PLAN_NOT_RUNNING");
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } stale)
        {
            return stale;
        }

        Complete(plan);
        await crewAttendance.EndPlanShiftsAsync(plan, null, new RecordRef(RecordType, plan.Id, plan.Code, plan.ZoneId), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await views.DetailAsync(plan, cancellationToken);
    }

    // ---- Shared with the line of a harvest plan ----

    /// <summary>Moves the plan to Completed, audited. Nothing is saved.</summary>
    internal void Complete(WorkDayPlan plan)
    {
        var from = plan.Status;
        plan.Status = WorkDayPlanStatus.Completed;
        plan.CompletedAt = timeProvider.GetUtcNow();
        unitOfWork.MarkChanged(plan);
        audit.Record(new AuditEntry("WorkDayPlan.StatusChanged", RecordType)
        {
            RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { Status = from.ToString() }, After = new { Status = plan.Status.ToString() },
        });
    }

    /// <summary>Moves the plan to Cancelled with the reason, audited. Nothing is saved.</summary>
    internal void Cancel(WorkDayPlan plan, string? reason)
    {
        var from = plan.Status;
        plan.Status = WorkDayPlanStatus.Cancelled;
        plan.CancelledAt = timeProvider.GetUtcNow();
        plan.CancelReason = reason;
        unitOfWork.MarkChanged(plan);
        audit.Record(new AuditEntry("WorkDayPlan.StatusChanged", RecordType)
        {
            RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { Status = from.ToString() }, After = new { Status = plan.Status.ToString() }, Reason = reason,
        });
    }

    // ---- Checking ----

    private sealed record Place(Guid ZoneId, FarmingZone Zone, Raft? Raft, Domain.Entities.Cultivation.NurseryBatch? Batch);

    /// <summary>The place of the plan, with what is wrong added to <paramref name="invalid"/>: a raft In Use in a zone In Use for a seeding plan; a zone In Use (and optionally its Nursing batch) for a nursery plan.</summary>
    private async Task<Place?> PlaceAsync(WorkDayPlanKind kind, NurseryPlanAction? action, Guid? raftId, Guid? zoneId, Guid? batchId, List<string> invalid, CancellationToken cancellationToken)
    {
        if (kind == WorkDayPlanKind.Nursery)
        {
            if (raftId is not null)
            {
                invalid.Add("Raft");
            }

            // Starting a batch names no batch; caring for one or completing it names the running batch.
            if (action == NurseryPlanAction.Start && batchId is not null || action is NurseryPlanAction.Care or NurseryPlanAction.Complete && batchId is null)
            {
                invalid.Add("Nursery batch");
            }

            // Tracked, so the plan points at the zone that is there and does not insert it again.
            var zone = zoneId is { } z && z != Guid.Empty ? await zones.GetForEditAsync(z, cancellationToken) : null;
            if (zone is null || zone.StatusId != StatusIds.Usage.InUse)
            {
                invalid.Add("Zone");
                return null;
            }

            Domain.Entities.Cultivation.NurseryBatch? batch = null;
            if (batchId is { } b)
            {
                batch = await batches.GetForEditAsync(b, cancellationToken);
                if (batch is null || batch.ZoneId != zone.Id || batch.StatusId != StatusIds.NurseryBatch.Nursing)
                {
                    invalid.Add("Nursery batch");
                }
            }

            return invalid.Count > 0 ? null : new Place(zone.Id, zone, null, batch);
        }

        if (batchId is not null)
        {
            invalid.Add("Nursery batch");
        }

        if (kind == WorkDayPlanKind.Other)
        {
            var otherZone = zoneId is { } oz && oz != Guid.Empty ? await zones.GetForEditAsync(oz, cancellationToken) : null;
            if (otherZone is null || otherZone.StatusId != StatusIds.Usage.InUse)
            {
                invalid.Add("Zone");
                return null;
            }

            Raft? onRaft = null;
            if (raftId is { } rid)
            {
                onRaft = rid == Guid.Empty ? null : await rafts.GetForEditAsync(rid, cancellationToken);
                if (onRaft is null || onRaft.StatusId != StatusIds.Usage.InUse || onRaft.ZoneId != otherZone.Id)
                {
                    invalid.Add("Raft");
                }
            }

            return invalid.Count > 0 ? null : new Place(otherZone.Id, otherZone, onRaft, null);
        }

        var raft = raftId is { } r && r != Guid.Empty ? await rafts.GetForEditAsync(r, cancellationToken) : null;
        if (raft is null || raft.StatusId != StatusIds.Usage.InUse || raft.Zone.StatusId != StatusIds.Usage.InUse)
        {
            invalid.Add("Raft");
            return null;
        }

        return invalid.Count > 0 ? null : new Place(raft.ZoneId, raft.Zone, raft, null);
    }

    /// <summary>
    /// The work shift a plan names: none when <paramref name="id"/> is empty; else an active shift that applies to the zone, or <paramref name="keep"/>, the one the plan already has. A shift that does not exist, is
    /// inactive or is for other zones is invalid.
    /// </summary>
    private async Task<(Domain.Entities.Labor.WorkShift? Shift, bool Invalid)> WorkShiftAsync(Guid? id, Guid zoneId, Guid? keep, CancellationToken cancellationToken)
    {
        if (id is not { } shiftId || shiftId == Guid.Empty)
        {
            return (null, false);
        }

        var shift = await workShifts.GetForEditAsync(shiftId, cancellationToken);
        return shift is not null && (shiftId == keep || shift.IsActive && shift.AppliesTo(zoneId)) ? (shift, false) : (null, true);
    }

    /// <summary>409 MSG-GEN-09: no job type In Use holds the kind of the plan, so its people could not be paid.</summary>
    internal static AppError JobTypeMissing(WorkDayPlanKind kind) => AppError.Conflict(
        UserMessages.PlanStaffingJobMissing(WorkDayPlanGateRules.KindName(kind)), new Dictionary<string, object?> { ["reasonCode"] = "JOB_TYPE_MISSING" });

    /// <summary>
    /// The job type of a plan of kind Other: In Use and not one of the three field jobs (400 <c>Job type</c> otherwise), except <paramref name="keep"/>, the one the plan already has. Any other kind has none (400 when one is sent).
    /// </summary>
    private async Task<Domain.Entities.Labor.JobType?> OtherJobAsync(WorkDayPlanKind? kind, Guid? jobTypeId, List<string> invalid, CancellationToken cancellationToken, Guid? keep = null)
    {
        if (kind != WorkDayPlanKind.Other)
        {
            if (jobTypeId is not null)
            {
                invalid.Add("Job type");
            }

            return null;
        }

        var job = jobTypeId is { } id && id != Guid.Empty ? await jobTypes.GetForEditAsync(id, cancellationToken) : null;
        if (job is null || !WorkDayPlanRules.UsableForOther(job) || job.StatusId != StatusIds.Usage.InUse && job.Id != keep)
        {
            invalid.Add("Job type");
            return null;
        }

        return job;
    }

    /// <summary>
    /// The source batch and the expected quantity of a plan: a Seeding plan needs both (400 naming the one missing or unreadable; <paramref name="optional"/> lets an older plan send neither), any other kind must send neither.
    /// A quantity of 0 or less is not read here: it is 409 BATCH_SHORT, with the other quantity checks.
    /// </summary>
    private static IEnumerable<string> SourceInvalid(WorkDayPlanKind kind, NurseryPlanAction? action, SaveWorkDayPlanRequest request, bool optional)
    {
        var seeding = kind == WorkDayPlanKind.Seeding;
        var starting = kind == WorkDayPlanKind.Nursery && action == NurseryPlanAction.Start;
        var sent = request.SourceNurseryBatchId is not null || request.SourceSeedLotId is not null || request.ExpectedQuantity is not null;
        // A batch is the source of a Seeding plan only, a seed lot the source of a Start plan only, and the quantity goes with either.
        if (!seeding && request.SourceNurseryBatchId is not null)
        {
            yield return WorkDayPlanSeedingChecks.SourceBatchField;
        }

        if (!starting && request.SourceSeedLotId is not null)
        {
            yield return WorkDayPlanNurseryChecks.SourceSeedLotField;
        }

        if (!seeding && !starting)
        {
            if (request.ExpectedQuantity is not null)
            {
                yield return WorkDayPlanSeedingChecks.ExpectedQuantityField;
            }

            yield break;
        }

        if (optional && !sent)
        {
            yield break;
        }

        if (seeding && (request.SourceNurseryBatchId is null || request.SourceNurseryBatchId == Guid.Empty))
        {
            yield return WorkDayPlanSeedingChecks.SourceBatchField;
        }

        if (starting && (request.SourceSeedLotId is null || request.SourceSeedLotId == Guid.Empty))
        {
            yield return WorkDayPlanNurseryChecks.SourceSeedLotField;
        }

        if (request.ExpectedQuantity is not { } quantity || quantity > PurchaseReceiptValidator.MaxQuantity || !PurchaseReceiptValidator.HasAllowedDecimals(quantity))
        {
            yield return WorkDayPlanSeedingChecks.ExpectedQuantityField;
        }
    }

    private static IEnumerable<string> CommonInvalid(SaveWorkDayPlanRequest request, DateOnly? date)
    {
        if (!WorkDayPlanRules.ValidRequiredPeople(request.RequiredPeople))
        {
            yield return "Required people";
        }

        if (request.Note?.Trim().Length > WorkDayPlanRules.MaxNoteLength)
        {
            yield return "Note";
        }

        if (request.StartsAt is { } start && date is { } day && BusinessClock.ToBusinessDate(start) != day)
        {
            yield return "Starts at";
        }

        if (request.ExpectedEndAt is { } end && (request.StartsAt is { } s && end <= s))
        {
            yield return "Expected end at";
        }
    }

    private static List<string> MissingTimes(SaveWorkDayPlanRequest request, WorkShift? shift)
    {
        var missing = new List<string>();
        if (shift is null && request.StartsAt is null)
        {
            missing.Add("Starts at");
        }

        if (shift is null && request.ExpectedEndAt is null)
        {
            missing.Add("Expected end at");
        }

        return missing;
    }

    /// <summary>The account in charge: the caller by default; the Owner may name a Zone Manager of the zone; a Zone Manager names itself.</summary>
    private async Task<Domain.Entities.Identity.Account?> ResponsibleAsync(AccountAccess who, Guid? requested, Guid zoneId, CancellationToken cancellationToken)
    {
        var id = requested ?? who.AccountId;
        if (id != who.AccountId && (!who.IsCooperativeOwner || (await access.ManagersOfZoneAsync(zoneId, cancellationToken)).All(m => m.Id != id)))
        {
            return null;
        }

        var account = await accounts.GetByIdAsync(id, cancellationToken);
        return account?.StatusId == StatusIds.Account.Active ? account : null;
    }

    private static object Snapshot(WorkDayPlan plan) => new
    {
        plan.Code, Kind = plan.Kind.ToString(), plan.WorkDate, plan.StartsAt, plan.ExpectedEndAt, plan.WorkShiftId, plan.ZoneId, plan.RaftId, plan.NurseryBatchId, plan.SourceNurseryBatchId, plan.SourceSeedLotLineId, NurseryAction = WorkDayPlanRules.ActionOf(plan)?.ToString(), plan.JobTypeId, plan.ExpectedQuantity, plan.ResponsibleAccountId, plan.RequiredPeople, plan.Note,
    };

    /// <summary>The loser of two parallel saves with one code answers MSG-GEN-02.</summary>
    private async Task<AppError?> SaveAsync(WorkDayPlan plan, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DuplicateRecordException)
        {
            var code = plan.Code;
            var planId = plan.Id;
            unitOfWork.DiscardChanges();
            return await codes.DuplicateAsync(code, planId, cancellationToken) is { } duplicate
                ? duplicate
                : AppError.Conflict(Common.Messages.UserMessages.AlreadyExists(WorkDayPlanCodeService.ObjectName));
        }
    }
}
