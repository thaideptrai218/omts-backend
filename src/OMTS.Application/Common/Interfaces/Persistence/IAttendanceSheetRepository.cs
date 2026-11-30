using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Common.Interfaces.Persistence;

/// <summary>
/// What the attendance sheet reads over a range of days for a set of employees, untracked, and the absence marks it writes. The assignments come with their raft, zone, job type and plan (with its work
/// shift); the plan members with their plan and its zone, raft, job type and work shift.
/// </summary>
public interface IAttendanceSheetRepository
{
    Task<IReadOnlyList<Attendance>> ListAttendancesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkAssignment>> ListAssignmentsAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>The members who are confirmed on a plan that is not cancelled and whose day is in the range.</summary>
    Task<IReadOnlyList<WorkDayPlanMember>> ListConfirmedMembersAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    Task<IReadOnlyList<AttendanceAbsence>> ListAbsencesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>The approved leave requests whose days overlap the range.</summary>
    Task<IReadOnlyList<EmployeeRequest>> ListApprovedLeaveAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>The mark of the employee on the day for the plan (null: the whole day), tracked.</summary>
    Task<AttendanceAbsence?> GetAbsenceAsync(Guid employeeId, DateOnly day, Guid? planId, CancellationToken cancellationToken);

    /// <summary>Every mark of the employee on the day, tracked.</summary>
    Task<IReadOnlyList<AttendanceAbsence>> ListAbsencesOfDayAsync(Guid employeeId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>The people of a plan (with their employee), for the choice of who worked in place of an absent member; untracked, by name.</summary>
    Task<IReadOnlyList<WorkDayPlanMember>> ListPlanMembersAsync(Guid planId, CancellationToken cancellationToken);

    /// <summary>The plan with its zone, raft, job type and work shift, untracked.</summary>
    Task<WorkDayPlan?> GetPlanAsync(Guid planId, CancellationToken cancellationToken);

    /// <summary>The requests of the filter with their employee, untracked, Awaiting review first and oldest first, then the others newest first.</summary>
    Task<IReadOnlyList<EmployeeRequest>> ListRequestsAsync(AttendanceRequestFilter filter, int take, CancellationToken cancellationToken);

    /// <summary>How many requests are Awaiting review, among the employees of these zones (null: every employee).</summary>
    Task<int> CountAwaitingRequestsAsync(IReadOnlyCollection<Guid>? zoneIds, CancellationToken cancellationToken);

    void AddAbsence(AttendanceAbsence absence);

    void RemoveAbsence(AttendanceAbsence absence);

    void RemoveAttendance(Attendance attendance);
}

/// <summary>The filter of the request list of the attendance sheet. A null <paramref name="StatusIds"/> lists Awaiting review, Approved and Rejected (not Cancelled).</summary>
/// <param name="Types">Only these types; null or empty: every type.</param>
/// <param name="Search">Part of the employee name, phone number or code.</param>
/// <param name="SentFrom">The first day (business time) the request was sent.</param>
/// <param name="SentTo">The last day the request was sent.</param>
/// <param name="ZoneIds">Only the requests of employees working in these zones (and seasonal workers); null: everyone.</param>
public sealed record AttendanceRequestFilter(
    IReadOnlyCollection<int>? StatusIds,
    IReadOnlyCollection<EmployeeRequestType>? Types,
    string? Search,
    DateOnly? SentFrom,
    DateOnly? SentTo,
    IReadOnlyCollection<Guid>? ZoneIds);
