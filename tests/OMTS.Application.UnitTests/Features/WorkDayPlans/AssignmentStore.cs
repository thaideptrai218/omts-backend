using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>The work assignments and attendance kept in memory; an assignment added gets its navigations as the database would give them.</summary>
internal sealed class AssignmentStore(IReadOnlyList<Employee> employees, IReadOnlyList<Raft> rafts, JobType job) : IWorkAssignmentRepository, IAttendanceRepository
{
    public List<WorkAssignment> Rows { get; } = [];
    public List<Attendance> Attendance { get; } = [];

    public Task<WorkAssignment?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Rows.FirstOrDefault(w => w.Id == id));

    public Task<IReadOnlyList<WorkAssignment>> ListDayAsync(DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WorkAssignment>>(Rows.Where(w => w.Date == day).ToList());

    public Task<IReadOnlyList<WorkAssignment>> ListOfEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WorkAssignment>>(Rows.Where(w => w.Date == day && employeeIds.Contains(w.EmployeeId)).ToList());

    public Task<IReadOnlyList<WorkAssignment>> ListOfEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<JobType>> GetJobTypesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobType>>(ids.Contains(job.Id) ? [job] : []);

    public Task<IReadOnlyList<WorkAssignment>> ListOfPlansAsync(IReadOnlyCollection<Guid> planIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<WorkAssignment>>(Rows.Where(w => w.WorkDayPlanId is { } p && planIds.Contains(p)).ToList());

    public Task<WorkAssignment?> FindFirstAsync(Guid employeeId, DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult(Rows.FirstOrDefault(w => w.EmployeeId == employeeId && w.Date == day && w.StartsAt is null));

    public void Add(WorkAssignment assignment)
    {
        assignment.Employee = employees.First(e => e.Id == assignment.EmployeeId);
        assignment.JobType = job;
        if (assignment.RaftId is { } raftId)
        {
            assignment.Raft = rafts.First(r => r.Id == raftId);
            assignment.Zone = assignment.Raft.Zone;
        }

        Rows.Add(assignment);
    }

    public void Remove(WorkAssignment assignment) => Rows.Remove(assignment);

    public Task<Attendance?> GetAsync(Guid employeeId, DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult(Attendance.FirstOrDefault(a => a.EmployeeId == employeeId && a.Date == day));

    Task<IReadOnlyList<Attendance>> IAttendanceRepository.ListOfEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Attendance>>(Attendance.Where(a => a.Date == day && employeeIds.Contains(a.EmployeeId)).ToList());

    Task<IReadOnlyList<Attendance>> IAttendanceRepository.ListDayAsync(DateOnly day, CancellationToken cancellationToken) => throw new NotSupportedException();

    Task<IReadOnlyList<Attendance>> IAttendanceRepository.ListOfEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Add(Attendance attendance) => Attendance.Add(attendance);
}
