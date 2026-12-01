using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Infrastructure.Persistence.Repositories;

internal sealed class AttendanceSheetRepository(OmtsDbContext db) : IAttendanceSheetRepository
{
    public async Task<IReadOnlyList<Attendance>> ListAttendancesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.Attendances.AsNoTracking().Where(a => a.Date >= from && a.Date <= to && employeeIds.Contains(a.EmployeeId)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkAssignment>> ListAssignmentsAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.WorkAssignments.AsNoTracking().Include(w => w.Raft).Include(w => w.JobType).Include(w => w.WorkDayPlan).ThenInclude(p => p!.WorkShift)
                .Where(w => w.Date >= from && w.Date <= to && employeeIds.Contains(w.EmployeeId))
                .OrderBy(w => w.Date).ThenBy(w => w.StartsAt)
                .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkDayPlanMember>> ListConfirmedMembersAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.Set<WorkDayPlanMember>().AsNoTracking()
                .Include(m => m.Plan).ThenInclude(p => p.Raft)
                .Include(m => m.Plan).ThenInclude(p => p.JobType)
                .Include(m => m.Plan).ThenInclude(p => p.WorkShift)
                .Where(m => employeeIds.Contains(m.EmployeeId) && (m.State == WorkDayMemberState.Accepted || m.State == WorkDayMemberState.ConfirmedOnBehalf)
                    && m.Plan.Status != WorkDayPlanStatus.Cancelled && m.Plan.WorkDate >= from && m.Plan.WorkDate <= to)
                .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AttendanceAbsence>> ListAbsencesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.AttendanceAbsences.AsNoTracking().Include(a => a.Substitute)
                .Where(a => a.Date >= from && a.Date <= to && employeeIds.Contains(a.EmployeeId)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeRequest>> ListApprovedLeaveAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.EmployeeRequests.AsNoTracking()
                .Where(r => employeeIds.Contains(r.EmployeeId) && r.Type == EmployeeRequestType.Leave && r.StatusId == StatusIds.EmployeeRequest.Approved
                    && r.FromDate <= to && r.ToDate >= from)
                .ToListAsync(cancellationToken);

    public Task<AttendanceAbsence?> GetAbsenceAsync(Guid employeeId, DateOnly day, Guid? planId, CancellationToken cancellationToken) =>
        db.AttendanceAbsences.FirstOrDefaultAsync(a => a.EmployeeId == employeeId && a.Date == day && a.WorkDayPlanId == planId, cancellationToken);

    public async Task<IReadOnlyList<AttendanceAbsence>> ListAbsencesOfDayAsync(Guid employeeId, DateOnly day, CancellationToken cancellationToken) =>
        await db.AttendanceAbsences.Where(a => a.EmployeeId == employeeId && a.Date == day).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkDayPlanMember>> ListPlanMembersAsync(Guid planId, CancellationToken cancellationToken) =>
        await db.Set<WorkDayPlanMember>().AsNoTracking().Include(m => m.Employee)
            .Where(m => m.PlanId == planId).OrderBy(m => m.Employee.FullName).ThenBy(m => m.EmployeeId).ToListAsync(cancellationToken);

    public Task<WorkDayPlan?> GetPlanAsync(Guid planId, CancellationToken cancellationToken) =>
        db.Set<WorkDayPlan>().AsNoTracking().Include(p => p.Raft).Include(p => p.JobType).Include(p => p.WorkShift).FirstOrDefaultAsync(p => p.Id == planId, cancellationToken);

    public async Task<IReadOnlyList<EmployeeRequest>> ListRequestsAsync(AttendanceRequestFilter filter, int take, CancellationToken cancellationToken)
    {
        var query = db.EmployeeRequests.AsNoTracking().Include(r => r.Employee).Include(r => r.ScanAttempt).ThenInclude(x => x!.WorkDayPlan).Include(r => r.ScanAttempt).ThenInclude(x => x!.Session).AsQueryable();
        query = filter.StatusIds is { Count: > 0 } statuses
            ? query.Where(r => statuses.Contains(r.StatusId))
            : query.Where(r => r.StatusId != StatusIds.EmployeeRequest.Cancelled);
        if (filter.Types is { Count: > 0 } types)
        {
            query = query.Where(r => types.Contains(r.Type));
        }

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(r => r.Employee.FullName.Contains(term) || (r.Employee.PhoneNumber != null && r.Employee.PhoneNumber.Contains(term))
                || (r.Employee.Code != null && r.Employee.Code.Contains(term)));
        }

        if (filter.SentFrom is { } from)
        {
            var start = BusinessClock.FromLocal(from.ToDateTime(TimeOnly.MinValue));
            query = query.Where(r => r.SentAt >= start);
        }

        if (filter.SentTo is { } to)
        {
            var end = BusinessClock.FromLocal(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
            query = query.Where(r => r.SentAt < end);
        }

        if (filter.ZoneIds is not null)
        {
            var visible = EmployeeZoneScope.InZones(filter.ZoneIds, true, DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)));
            var visibleIds = await db.Employees.AsNoTracking().Where(visible).Select(e => e.Id).ToListAsync(cancellationToken);
            query = query.Where(r => visibleIds.Contains(r.EmployeeId));
        }

        var awaiting = StatusIds.EmployeeRequest.AwaitingReview;
        return await query
            .OrderByDescending(r => r.StatusId == awaiting)
            .ThenBy(r => r.StatusId == awaiting ? r.SentAt : DateTimeOffset.MaxValue)
            .ThenByDescending(r => r.SentAt)
            .ThenBy(r => r.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> CountAwaitingRequestsAsync(IReadOnlyCollection<Guid>? zoneIds, CancellationToken cancellationToken)
    {
        var query = db.EmployeeRequests.AsNoTracking().Where(r => r.StatusId == StatusIds.EmployeeRequest.AwaitingReview);
        if (zoneIds is not null)
        {
            var visible = EmployeeZoneScope.InZones(zoneIds, true, DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7)));
            var visibleIds = await db.Employees.AsNoTracking().Where(visible).Select(e => e.Id).ToListAsync(cancellationToken);
            query = query.Where(r => visibleIds.Contains(r.EmployeeId));
        }

        return await query.CountAsync(cancellationToken);
    }

    public void AddAbsence(AttendanceAbsence absence) => db.AttendanceAbsences.Add(absence);

    public void RemoveAbsence(AttendanceAbsence absence) => db.AttendanceAbsences.Remove(absence);

    public void RemoveAttendance(Attendance attendance) => db.Attendances.Remove(attendance);
}
