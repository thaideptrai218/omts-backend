using OMTS.Application.Features.Authorization;
using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.Purchasing;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>Builds the answers of the work-day plans, with the buttons the caller may press.</summary>
public sealed class WorkDayPlanViews(IAccountRepository accounts, IWorkDayPlanRepository plans, WorkDayPlanAccess access, TimeProvider timeProvider, IAttendanceRepository? attendances = null, IWorkAssignmentRepository? assignments = null, IAttendanceSessionRepository? sessions = null)
{
    /// <summary>The plan with its members and outsider lines.</summary>
    public async Task<WorkDayPlanItem> DetailAsync(WorkDayPlan plan, CancellationToken cancellationToken) =>
        (await BuildAsync([plan], true, cancellationToken))[0];

    /// <summary>The plans as list rows (without members and outsider lines).</summary>
    public Task<IReadOnlyList<WorkDayPlanItem>> ListAsync(IReadOnlyList<WorkDayPlan> list, CancellationToken cancellationToken) => BuildAsync(list, false, cancellationToken);

    private async Task<IReadOnlyList<WorkDayPlanItem>> BuildAsync(IReadOnlyList<WorkDayPlan> list, bool detail, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        var names = new Dictionary<Guid, string>();
        var vouchers = new Dictionary<Guid, string>();
        IReadOnlyDictionary<Guid, WorkDayPlanRecordRow> records = new Dictionary<Guid, WorkDayPlanRecordRow>();
        var attended = new Dictionary<(Guid EmployeeId, DateOnly Day), Attendance>();
        var work = Enumerable.Empty<WorkAssignment>().ToLookup(a => (a.EmployeeId, a.Date));
        var evidence = AttendanceEvidenceIndex.Empty;
        if (detail)
        {
            var ids = list.SelectMany(p => p.Members.Select(m => m.ConfirmedByAccountId).Concat(p.OutsiderHires.Select(h => h.PaidByAccountId))).OfType<Guid>().Distinct().ToList();
            if (ids.Count > 0)
            {
                names = (await accounts.GetDisplayNamesAsync(ids, cancellationToken)).ToDictionary(x => x.Key, x => x.Value);
            }

            vouchers = (await plans.VoucherCodesAsync(list.SelectMany(p => p.OutsiderHires).Select(h => h.CashVoucherId).OfType<Guid>().ToList(), cancellationToken))
                .ToDictionary(x => x.Key, x => x.Value);
            records = await plans.RecordsOfAsync(list.Select(p => p.Id).ToList(), cancellationToken);
            if (attendances is not null)
            {
                var periods = new List<WorkAssignment>();
                foreach (var day in list.GroupBy(p => p.WorkDate))
                {
                    var employees = day.SelectMany(p => p.Members.Select(m => m.EmployeeId)).Distinct().ToList();
                    foreach (var record in employees.Count == 0 ? [] : await attendances.ListOfEmployeesAsync(employees, day.Key, cancellationToken))
                    {
                        attended[(record.EmployeeId, day.Key)] = record;
                    }

                    if (assignments is not null && employees.Count > 0)
                    {
                        periods.AddRange(await assignments.ListOfEmployeesAsync(employees, day.Key, cancellationToken));
                    }
                }

                work = periods.ToLookup(a => (a.EmployeeId, a.Date));
            }

            if (sessions is not null)
            {
                var people = list.SelectMany(p => p.Members.Select(m => m.EmployeeId)).Distinct().ToList();
                evidence = await AttendanceEvidenceIndex.LoadAsync(sessions, accounts, people, list.Min(p => p.WorkDate), list.Max(p => p.WorkDate), cancellationToken);
            }
        }

        var today = timeProvider.Today();
        return list.Select(p => ViewOf(p, who, detail, names, vouchers, records, attended, work, evidence, today)).ToList();
    }

    private static WorkDayPlanItem ViewOf(
        WorkDayPlan p, AccountAccess? who, bool detail, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, string> vouchers,
        IReadOnlyDictionary<Guid, WorkDayPlanRecordRow> records, IReadOnlyDictionary<(Guid EmployeeId, DateOnly Day), Attendance> attended,
        ILookup<(Guid EmployeeId, DateOnly Date), WorkAssignment> work, AttendanceEvidenceIndex evidence, DateOnly today)
    {
        var confirmed = p.Members.Count(m => m.IsConfirmed);
        var outsiders = p.OutsiderHires.Sum(h => h.People);
        var present = confirmed + outsiders;
        var open = WorkDayPlanRules.Open(p.Status);
        var mayEdit = who is not null && WorkDayPlanAccess.MayEdit(who, p);
        var mayStaff = who is not null && WorkDayPlanAccess.MayStaff(who, p);
        var allowed = new WorkDayPlanAllowed(
            CanEdit: open && mayEdit,
            CanCancel: open && who is not null && WorkDayPlanAccess.MayCancel(who, p),
            CanComplete: p.Status is WorkDayPlanStatus.Ready or WorkDayPlanStatus.Locked or WorkDayPlanStatus.InProgress && p.WorkDate <= today && WorkDayPlanRules.AllowsManualComplete(p) && mayStaff,
            CanStaff: open && mayStaff,
            CanSetRequiredPeople: open && mayEdit,
            CanPayOutsiders: p.Status != WorkDayPlanStatus.Cancelled && who is not null && WorkDayPlanAccess.MayPayOutsiders(who),
            CanTakeAttendance: p.WorkDate == today && WorkDayPlanAccess.TakesAttendance(p.Status) && who is not null && WorkDayPlanAccess.MayTakeAttendance(who, p),
            CanLock: p.WorkDate >= today && WorkDayPlanRules.CanLock(p.Status) && who is not null && WorkDayPlanAccess.MayLock(who, p),
            CanUnlock: p.WorkDate >= today && p.Status == WorkDayPlanStatus.Locked && who is not null && WorkDayPlanAccess.MayLock(who, p));
        return new WorkDayPlanItem(
            p.Id, p.Code, p.Kind, p.Status, p.WorkDate, p.StartsAt, p.ExpectedEndAt,
            new WorkDayPlanZoneRef(p.Zone.Id, p.Zone.Code, p.Zone.Name),
            p.Raft is { } raft ? new WorkDayPlanRaftRef(raft.Id, raft.Code) : null,
            p.NurseryBatch is { } batch ? new WorkDayPlanBatchRef(batch.Id, batch.Code) : null,
            p.HarvestPlanLine is { } line ? new WorkDayPlanHarvestRef(line.PlanId, line.Plan.Code, line.Id, line.LineNumber) : null,
            new WorkDayPlanAccountRef(p.ResponsibleAccountId, p.ResponsibleAccount.DisplayName),
            p.CreatorAccount.DisplayName,
            p.RequiredPeople,
            new WorkDayPlanStaffingView(p.RequiredPeople, confirmed, outsiders, present, Math.Max(0, p.RequiredPeople - present), p.Members.Count(m => m.State == WorkDayMemberState.Invited), present >= p.RequiredPeople, WorkDayPlanRules.ShortWarning(p)),
            p.Note, p.CompletedAt, p.CancelledAt, p.CancelReason, allowed, p.CreatedAt, RowVersionGuard.Encode(p.RowVersion),
            detail ? p.Members.OrderBy(m => m.Employee.FullName, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.Id).Select(m => MemberOf(m, p, names, attended.GetValueOrDefault((m.EmployeeId, p.WorkDate)), work[(m.EmployeeId, p.WorkDate)].ToList(), evidence)).ToList() : null,
            detail ? p.OutsiderHires.OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).Select(h => OutsiderOf(h, names, vouchers)).ToList() : null,
            records.TryGetValue(p.Id, out var record) ? new WorkDayPlanRecordRef(record.Kind, record.Id, record.Code, record.CycleId) : null,
            p.SourceNurseryBatch is { } source ? new WorkDayPlanBatchRef(source.Id, source.Code) : null,
            p.ExpectedQuantity,
            WorkDayPlanRules.ActionOf(p),
            p.SourceSeedLotLine is { } lot ? new WorkDayPlanSeedLotRef(lot.Id, DocumentCodes.SeedLotCode(lot.Receipt.Code, lot.LineNumber), lot.Item?.Name) : null,
            ProductOf(p),
            WorkDayPlanRules.AllowsManualComplete(p),
            p.Kind == WorkDayPlanKind.Other && p.JobType is { } job ? new WorkDayPlanJobTypeRef(job.Id, job.Name) : null,
            p.PurchaseRequest is { } r && p.JobTypeId is null
                ? new WorkDayPlanPurchaseRef(r.Id, r.Code, r.Customer.Name, r.ProductName, PurchaseRequestRules.AgreedCages(r), r.AgreedPickupDate ?? r.PickupDate)
                : null,
            p.WorkShift is { } shift ? new WorkDayPlanShiftRef(shift.Id, shift.Name, shift.Start, shift.End, shift.BreakMinutes, shift.CheckInFrom, shift.CheckInTo) : null);
    }

    /// <summary>The kind of oyster of the plan: the one of its source batch (Seeding), of its source seed lot (nursery Start) or of the batch it works on (nursery Care and Complete); null when it has none.</summary>
    private static WorkDayPlanProductRef? ProductOf(WorkDayPlan p)
    {
        var item = p.Kind switch
        {
            WorkDayPlanKind.Seeding => p.SourceNurseryBatch?.SeedLotLine.Item,
            WorkDayPlanKind.Nursery => p.SourceSeedLotLine?.Item ?? p.NurseryBatch?.SeedLotLine.Item,
            _ => null,
        };
        return item?.Product is { } product ? new WorkDayPlanProductRef(product.Id, product.Name) : null;
    }

    /// <summary>A member with the check-in and check-out of this plan: work on another plan of the day is not shown here.</summary>
    private static WorkDayMemberView MemberOf(
        WorkDayPlanMember m, WorkDayPlan plan, IReadOnlyDictionary<Guid, string> names, Attendance? attendance, IReadOnlyCollection<WorkAssignment> periods, AttendanceEvidenceIndex evidence)
    {
        var (checkIn, checkOut) = WorkPeriods.TimesOf(plan.Id, attendance, periods);
        var (scanIn, scanOut) = (
            checkIn is null ? null : evidence.EvidenceOf(m.EmployeeId, plan.Id, plan.WorkDate, isCheckIn: true), checkOut is null ? null : evidence.EvidenceOf(m.EmployeeId, plan.Id, plan.WorkDate, isCheckIn: false));
        var checkInMethod = MethodOf(checkIn, attendance?.CheckInAt, attendance?.CheckInMethod, scanIn);
        var checkOutMethod = MethodOf(checkOut, attendance?.CheckOutAt, attendance?.CheckOutMethod, scanOut);
        var refused = evidence.RefusedOf(m.EmployeeId, plan.Id, plan.WorkDate);
        return new(
        m.Id, m.EmployeeId, m.Employee.Code, m.Employee.FullName, m.Employee.PhoneNumber, m.State, m.InvitedAt, m.Deadline, m.RespondedAt, m.Reason,
        m.ConfirmedByAccountId is { } by ? names.GetValueOrDefault(by) : null, m.Employee.AccountId is not null, m.WorkAssignmentId, RowVersionGuard.Encode(m.RowVersion),
        checkIn, checkOut, checkInMethod, checkOutMethod, m.Employee.Account?.ZaloAccountId is not null,
            AttendanceEvidenceIndex.Backed(scanIn, checkIn, attendance?.CheckInAt, attendance?.CheckInMethod),
            AttendanceEvidenceIndex.Backed(scanOut, checkOut, attendance?.CheckOutAt, attendance?.CheckOutMethod),
            refused.Count > 0, refused);
    }

    /// <summary>The method of the record when the plan shows its time; a time of an earlier or later session of the day is a scan when one backs it, else recorded by hand.</summary>
    private static AttendanceMethod? MethodOf(DateTimeOffset? shown, DateTimeOffset? recorded, AttendanceMethod? method, AttendanceEvidence? scan) =>
        shown is null ? null : shown == recorded ? method : scan is { Accepted: true } ? AttendanceMethod.PlanCode : AttendanceMethod.Manual;

    private static PlanOutsiderHireView OutsiderOf(PlanOutsiderHire h, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<Guid, string> vouchers) => new(
        h.Id, h.People, h.RatePerSession, h.Amount, h.PayeeName, h.Note, h.IsPaid, h.CashVoucherId, h.CashVoucherId is { } v ? vouchers.GetValueOrDefault(v) : null,
        h.PaidAt, h.PaidByAccountId is { } by ? names.GetValueOrDefault(by) : null, RowVersionGuard.Encode(h.RowVersion));
}
