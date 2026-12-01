using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Infrastructure.Persistence.Repositories.Workforce;

internal sealed class WorkDayPlanRepository(OmtsDbContext db) : IWorkDayPlanRepository
{
    // The older plan of one raft and one job type, with the purchase request it may be tied to.
    private IQueryable<WorkDayPlan> Plans => db.Set<WorkDayPlan>()
        .Include(p => p.Zone).Include(p => p.Raft).Include(p => p.JobType)
        .Include(p => p.CreatorAccount).Include(p => p.ResponsibleAccount)
        .Include(p => p.PurchaseRequest!).ThenInclude(r => r.ShiftInvitations).ThenInclude(i => i.Employee).ThenInclude(e => e.Account);

    // The work-day plan with everything the rules and the views read.
    private IQueryable<WorkDayPlan> Full => db.Set<WorkDayPlan>()
        .Include(p => p.Zone).Include(p => p.Raft).Include(p => p.JobType).Include(p => p.WorkShift)
        .Include(p => p.NurseryBatch!).ThenInclude(b => b.SeedLotLine).ThenInclude(l => l.Item!).ThenInclude(i => i.Product)
        .Include(p => p.SourceNurseryBatch!).ThenInclude(b => b.SeedLotLine).ThenInclude(l => l.Item!).ThenInclude(i => i.Product)
        .Include(p => p.SourceSeedLotLine!).ThenInclude(l => l.Receipt)
        .Include(p => p.SourceSeedLotLine!).ThenInclude(l => l.Item!).ThenInclude(i => i.Product)
        .Include(p => p.CreatorAccount).Include(p => p.ResponsibleAccount)
        .Include(p => p.HarvestPlanLine!).ThenInclude(l => l.Plan)
        .Include(p => p.PurchaseRequest!).ThenInclude(r => r.Customer)
        .Include(p => p.Members).ThenInclude(m => m.Employee).ThenInclude(e => e.Account)
        .Include(p => p.OutsiderHires)
        .AsSplitQuery();

    // The plan of the older staffing of a request has a job type; the harvest plan made for a request since 29/11/2026 has none (HarvestForPurchaseAsync).
    public Task<WorkDayPlan?> ForPurchaseAsync(Guid purchaseRequestId, CancellationToken ct) =>
        Plans.FirstOrDefaultAsync(p => p.PurchaseRequestId == purchaseRequestId && p.JobTypeId != null, ct);

    public Task<WorkDayPlan?> HarvestForPurchaseAsync(Guid purchaseRequestId, CancellationToken ct) => Full.FirstOrDefaultAsync(p =>
        p.PurchaseRequestId == purchaseRequestId && p.JobTypeId == null && p.HarvestPlanLineId == null && p.Kind == WorkDayPlanKind.Harvest
        && p.Status != WorkDayPlanStatus.Cancelled, ct);

    public async Task<IReadOnlyList<WorkDayPlan>> HarvestForPurchasesAsync(IReadOnlyCollection<Guid> purchaseRequestIds, CancellationToken ct) =>
        purchaseRequestIds.Count == 0
            ? []
            : await db.Set<WorkDayPlan>().AsNoTracking().Where(p =>
                p.PurchaseRequestId != null && purchaseRequestIds.Contains(p.PurchaseRequestId.Value) && p.JobTypeId == null && p.HarvestPlanLineId == null
                && p.Kind == WorkDayPlanKind.Harvest && p.Status != WorkDayPlanStatus.Cancelled).ToListAsync(ct);
    public async Task<IReadOnlyList<Account>> ResponsibleCandidatesAsync(CancellationToken ct) =>
        await db.Accounts.Where(a => a.SubjectType == SubjectType.Staff && a.StatusId == StatusIds.Account.Active)
            .OrderBy(a => a.DisplayName).ToListAsync(ct);
    public void Add(WorkDayPlan plan) => db.Set<WorkDayPlan>().Add(plan);

    public Task<WorkDayPlan?> GetForEditAsync(Guid id, CancellationToken ct) => Full.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<WorkDayPlan?> GetByLineForEditAsync(Guid lineId, CancellationToken ct) => Full.FirstOrDefaultAsync(p => p.HarvestPlanLineId == lineId, ct);

    public async Task<IReadOnlyList<WorkDayPlan>> ListByLinesForEditAsync(IReadOnlyCollection<Guid> lineIds, CancellationToken ct)
    {
        var ids = lineIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await Full.Where(p => p.HarvestPlanLineId != null && ids.Contains(p.HarvestPlanLineId.Value)).ToListAsync(ct);
    }

    public Task<WorkDayPlan?> FindOperationForEditAsync(Guid creatorId, Guid operationId, CancellationToken ct) =>
        Full.FirstOrDefaultAsync(p => p.CreatorAccountId == creatorId && p.ClientOperationId == operationId, ct);

    public Task<WorkDayPlan?> FindByCodeAsync(string code, Guid? exceptPlanId, CancellationToken ct) =>
        db.Set<WorkDayPlan>().AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Id != exceptPlanId, ct);

    public async Task<IReadOnlyList<WorkDayPlan>> ListAsync(WorkDayPlanFilter filter, CancellationToken ct)
    {
        var query = Full.AsNoTracking().Where(p => p.WorkDate >= filter.From && p.WorkDate <= filter.To);
        if (filter.ZoneIds is { Count: > 0 } zones)
        {
            var ids = zones.ToList();
            query = query.Where(p => ids.Contains(p.ZoneId));
        }

        if (filter.Kind is { } kind)
        {
            query = query.Where(p => p.Kind == kind);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(p => p.Status == status);
        }

        return await query.OrderBy(p => p.WorkDate).ThenBy(p => p.Code).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> ListPlanIdsWithOverdueInvitationsAsync(DateTimeOffset now, CancellationToken ct) =>
        await db.Set<WorkDayPlanMember>().AsNoTracking()
            .Where(m => m.State == WorkDayMemberState.Invited && m.Deadline != null && m.Deadline <= now)
            .Select(m => m.PlanId).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<WorkDayPlanMember>> ListMembersOnDayAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly day, Guid exceptPlanId, CancellationToken ct)
    {
        var ids = employeeIds.ToList();
        return await db.Set<WorkDayPlanMember>()
            .Include(m => m.Plan).ThenInclude(p => p.Members)
            .Include(m => m.Plan).ThenInclude(p => p.OutsiderHires)
            .Include(m => m.Plan).ThenInclude(p => p.ResponsibleAccount)
            .Include(m => m.Employee)
            .Where(m => ids.Contains(m.EmployeeId) && m.Plan.WorkDate == day && m.PlanId != exceptPlanId
                && (m.State == WorkDayMemberState.Accepted || m.State == WorkDayMemberState.ConfirmedOnBehalf))
            .AsSplitQuery()
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<WorkDayPlan>> ListPlansOfEmployeeAsync(Guid employeeId, DateOnly from, CancellationToken ct) =>
        await db.Set<WorkDayPlan>().AsNoTracking()
            .Include(p => p.Zone).Include(p => p.Raft).Include(p => p.JobType).Include(p => p.ResponsibleAccount)
            .Include(p => p.Members).Include(p => p.OutsiderHires)
            .Where(p => p.WorkDate >= from && p.Members.Any(m => m.EmployeeId == employeeId))
            .OrderBy(p => p.WorkDate).ThenBy(p => p.Code)
            .AsSplitQuery()
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PlanOutsiderHire>> ListOutsiderHiresAsync(DateOnly from, DateOnly to, CancellationToken ct) =>
        await db.Set<PlanOutsiderHire>().AsNoTracking().Include(h => h.Plan)
            .Where(h => h.Plan.WorkDate >= from && h.Plan.WorkDate <= to && h.Plan.Status != WorkDayPlanStatus.Cancelled)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PlanOutsiderHire>> ListOutsiderLinesAsync(OutsiderHireFilter filter, CancellationToken ct)
    {
        var lines = db.Set<PlanOutsiderHire>().AsNoTracking()
            .Include(h => h.Plan).ThenInclude(p => p.Zone)
            .Include(h => h.Plan).ThenInclude(p => p.Raft)
            .Where(h => h.Plan.Status != WorkDayPlanStatus.Cancelled);
        if (filter.From is { } from)
        {
            lines = lines.Where(h => h.Plan.WorkDate >= from);
        }

        if (filter.To is { } to)
        {
            lines = lines.Where(h => h.Plan.WorkDate <= to);
        }

        if (filter.ZoneIds is { } zoneIds)
        {
            lines = lines.Where(h => zoneIds.Contains(h.Plan.ZoneId));
        }

        if (filter.Paid is { } paid)
        {
            lines = paid ? lines.Where(h => h.CashVoucherId != null) : lines.Where(h => h.CashVoucherId == null);
        }

        return await lines.OrderBy(h => h.Plan.WorkDate).ThenBy(h => h.Plan.Code).ThenBy(h => h.CreatedAt).ThenBy(h => h.Id).ToListAsync(ct);
    }

    public Task<PlanOutsiderHire?> GetOutsiderForEditAsync(Guid id, CancellationToken ct) =>
        db.Set<PlanOutsiderHire>().Include(h => h.Plan).FirstOrDefaultAsync(h => h.Id == id, ct);

    public async Task<IReadOnlyDictionary<Guid, string>> VoucherCodesAsync(IReadOnlyCollection<Guid> voucherIds, CancellationToken ct)
    {
        var ids = voucherIds.Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.CashVouchers.AsNoTracking().Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Code, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, WorkDayPlanRecordRow>> RecordsOfAsync(IReadOnlyCollection<Guid> planIds, CancellationToken ct)
    {
        var ids = planIds.Distinct().ToList();
        var rows = new Dictionary<Guid, WorkDayPlanRecordRow>();
        if (ids.Count == 0)
        {
            return rows;
        }

        var sessions = await db.Set<SeedingRecord>().AsNoTracking().Where(r => r.WorkDayPlanId != null && ids.Contains(r.WorkDayPlanId.Value))
            .Select(r => new { PlanId = r.WorkDayPlanId!.Value, r.Id, r.CycleId }).ToListAsync(ct);
        foreach (var session in sessions)
        {
            rows[session.PlanId] = new WorkDayPlanRecordRow(session.PlanId, "SeedingRecord", session.Id, null, session.CycleId);
        }

        var batches = await db.Set<NurseryBatch>().AsNoTracking().Where(b => b.WorkDayPlanId != null && ids.Contains(b.WorkDayPlanId.Value))
            .Select(b => new { PlanId = b.WorkDayPlanId!.Value, b.Id, b.Code }).ToListAsync(ct);
        foreach (var batch in batches)
        {
            rows[batch.PlanId] = new WorkDayPlanRecordRow(batch.PlanId, "NurseryBatch", batch.Id, batch.Code, null);
        }

        return rows;
    }

    public async Task<IReadOnlyDictionary<Guid, decimal>> ReservedByBatchAsync(IReadOnlyCollection<Guid> batchIds, Guid? exceptPlanId, CancellationToken ct)
    {
        var ids = batchIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var open = new[] { WorkDayPlanStatus.Staffing, WorkDayPlanStatus.Ready, WorkDayPlanStatus.InProgress };
        return await db.Set<WorkDayPlan>().AsNoTracking()
            .Where(p => p.Kind == WorkDayPlanKind.Seeding && p.SourceNurseryBatchId != null && ids.Contains(p.SourceNurseryBatchId.Value) && open.Contains(p.Status) && p.Id != exceptPlanId)
            .GroupBy(p => p.SourceNurseryBatchId!.Value)
            .Select(g => new { BatchId = g.Key, Reserved = g.Sum(p => p.ExpectedQuantity ?? 0m) })
            .ToDictionaryAsync(x => x.BatchId, x => x.Reserved, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, decimal>> ReservedBySeedLotAsync(IReadOnlyCollection<Guid> lotLineIds, Guid? exceptPlanId, CancellationToken ct)
    {
        var ids = lotLineIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, decimal>();
        }

        var open = new[] { WorkDayPlanStatus.Staffing, WorkDayPlanStatus.Ready, WorkDayPlanStatus.InProgress };
        return await db.Set<WorkDayPlan>().AsNoTracking()
            .Where(p => p.Kind == WorkDayPlanKind.Nursery && p.SourceSeedLotLineId != null && ids.Contains(p.SourceSeedLotLineId.Value) && open.Contains(p.Status) && p.Id != exceptPlanId)
            .GroupBy(p => p.SourceSeedLotLineId!.Value)
            .Select(g => new { LotId = g.Key, Reserved = g.Sum(p => p.ExpectedQuantity ?? 0m) })
            .ToDictionaryAsync(x => x.LotId, x => x.Reserved, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> CodesAsync(IReadOnlyCollection<Guid> planIds, CancellationToken ct)
    {
        var ids = planIds.Distinct().ToList();
        return ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Set<WorkDayPlan>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Code, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, WorkDayPlanRef>> PlansOfHarvestLotsAsync(IReadOnlyCollection<Guid> lotIds, CancellationToken ct)
    {
        var ids = lotIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, WorkDayPlanRef>();
        }

        var rows = await db.HarvestLots.AsNoTracking()
            .Where(l => ids.Contains(l.Id) && l.HarvestPlanLine != null && l.HarvestPlanLine.WorkDayPlan != null)
            .Select(l => new { LotId = l.Id, PlanId = l.HarvestPlanLine!.WorkDayPlan!.Id, l.HarvestPlanLine.WorkDayPlan.Code })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.LotId, r => new WorkDayPlanRef(r.PlanId, r.Code));
    }

    public void AddMember(WorkDayPlanMember member) => db.Set<WorkDayPlanMember>().Add(member);
    public void RemoveMember(WorkDayPlanMember member) => db.Set<WorkDayPlanMember>().Remove(member);
    public void AddOutsider(PlanOutsiderHire hire) => db.Set<PlanOutsiderHire>().Add(hire);
    public void RemoveOutsider(PlanOutsiderHire hire) => db.Set<PlanOutsiderHire>().Remove(hire);
}
