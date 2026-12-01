using Microsoft.EntityFrameworkCore;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Infrastructure.Persistence.Repositories;

internal sealed class AttendanceSessionRepository(OmtsDbContext db) : IAttendanceSessionRepository
{
    public Task<AttendanceSession?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.AttendanceSessions.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public Task<AttendanceSession?> FindUnclosedAsync(Guid planId, bool isCheckIn, CancellationToken cancellationToken) =>
        db.AttendanceSessions.FirstOrDefaultAsync(s => s.WorkDayPlanId == planId && s.IsCheckIn == isCheckIn && s.ClosedAt == null, cancellationToken);

    public async Task<IReadOnlyList<AttendanceScanAttempt>> ListOfSessionAsync(Guid sessionId, CancellationToken cancellationToken) =>
        await db.AttendanceScanAttempts.AsNoTracking().Include(a => a.Employee).Where(a => a.SessionId == sessionId).OrderBy(a => a.At).ThenBy(a => a.Id).ToListAsync(cancellationToken);

    public Task<bool> DeviceUsedByAnotherAsync(Guid sessionId, string deviceHash, Guid employeeId, CancellationToken cancellationToken) =>
        db.AttendanceScanAttempts.AsNoTracking().AnyAsync(
            a => a.SessionId == sessionId && a.DeviceHash == deviceHash && a.Outcome == AttendanceScanOutcome.Accepted && a.EmployeeId != employeeId, cancellationToken);

    public Task<AttendanceScanAttempt?> GetAttemptAsync(Guid id, CancellationToken cancellationToken) =>
        db.AttendanceScanAttempts.AsNoTracking().Include(a => a.WorkDayPlan).FirstOrDefaultAsync(a => a.Id == id, cancellationToken);

    public async Task<IReadOnlyList<AttendanceScanAttempt>> ListRefusedOfPlanAsync(Guid employeeId, Guid planId, CancellationToken cancellationToken) =>
        await db.AttendanceScanAttempts.AsNoTracking()
            .Where(a => a.EmployeeId == employeeId && a.WorkDayPlanId == planId && a.Outcome == AttendanceScanOutcome.Refused)
            .OrderBy(a => a.At).ThenBy(a => a.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AttendanceScanAttempt>> ListForSheetAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.AttendanceScanAttempts.AsNoTracking().Include(a => a.Session)
                .Where(a => a.Date >= from && a.Date <= to && employeeIds.Contains(a.EmployeeId))
                .OrderBy(a => a.At).ThenBy(a => a.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeRequest>> ListApprovedWithScanAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        employeeIds.Count == 0
            ? []
            : await db.EmployeeRequests.AsNoTracking().Include(r => r.ScanAttempt).ThenInclude(a => a!.Session)
                .Where(r => r.ScanAttemptId != null && r.StatusId == StatusIds.EmployeeRequest.Approved && employeeIds.Contains(r.EmployeeId) && r.FromDate >= from && r.FromDate <= to)
                .ToListAsync(cancellationToken);

    public async Task<int> ClearCoordinatesBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        // Batches keep each save small; the statement is repeatable, so a failure in between is finished by the next run.
        const int batchSize = 500;
        var changed = 0;
        while (true)
        {
            var scans = await db.AttendanceScanAttempts.Where(a => a.At < cutoff && (a.Latitude != null || a.Longitude != null)).OrderBy(a => a.At).Take(batchSize).ToListAsync(cancellationToken);
            foreach (var scan in scans)
            {
                (scan.Latitude, scan.Longitude) = (null, null);
            }

            if (scans.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            changed += scans.Count;
            if (scans.Count < batchSize)
            {
                break;
            }
        }

        while (true)
        {
            var origins = await db.AttendanceSessions.Where(s => s.OpenedAt < cutoff && (s.OriginLatitude != null || s.OriginLongitude != null)).OrderBy(s => s.OpenedAt).Take(batchSize).ToListAsync(cancellationToken);
            foreach (var origin in origins)
            {
                (origin.OriginLatitude, origin.OriginLongitude) = (null, null);
            }

            if (origins.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            changed += origins.Count;
            if (origins.Count < batchSize)
            {
                break;
            }
        }

        return changed;
    }

    public void Add(AttendanceSession session) => db.AttendanceSessions.Add(session);

    public void Add(AttendanceScanAttempt attempt) => db.AttendanceScanAttempts.Add(attempt);
}
