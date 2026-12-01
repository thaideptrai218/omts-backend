using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Labor.Work;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor.Payrolls;

/// <summary>What happened on one day of a payroll period for one employee, as the payslip explains it.</summary>
public enum PayslipDayStatus
{
    /// <summary>Đủ vào-ra: complete attendance that was paid by an hourly or shift rate.</summary>
    Paid,

    /// <summary>Dưới mức tính công: complete attendance whose hours do not reach the first row of the công table (0 công), or no whole minutes of work.</summary>
    BelowThreshold,

    /// <summary>Chấm công thiếu: only a check-in or only a check-out; no hours are counted.</summary>
    Incomplete,

    /// <summary>Chưa chấm công: work was assigned for the day and no attendance was recorded.</summary>
    NotCheckedIn,

    /// <summary>Nghỉ có phép: an absence marked as excused, or an approved leave request, and no attendance.</summary>
    LeaveExcused,

    /// <summary>Nghỉ không phép: an absence marked as unexcused, and no attendance.</summary>
    LeaveUnexcused,

    /// <summary>Chưa có đơn giá: work whose job type has no hourly or shift rate in force on the day.</summary>
    Unrated,

    /// <summary>Chưa thiết lập lương: a Staff employee with no salary setup in force on a day they worked or were assigned.</summary>
    NoSetup,

    /// <summary>Lương cố định: attendance of an employee on a fixed monthly salary, which attendance does not change.</summary>
    FixedSalary,

    /// <summary>Không có lịch: nothing that day: no assignment, no attendance, no absence.</summary>
    NoSchedule,
}

/// <summary>One job type worked on a day: its minutes, the shifts counted, the rate in force and the amount; <c>Unrated</c> when the job has no rate (rate and amount are 0).</summary>
public sealed record PayrollSlipDayJob(
    string JobName, PayLineKind Kind, int Minutes, decimal Hours, decimal Shifts, decimal Rate, decimal Amount, bool Unrated, string? RaftCodes);

/// <summary>
/// One day of the payroll period of a payslip, whatever happened on it. <c>Status</c> is the name of a <see cref="PayslipDayStatus"/> and <c>StatusName</c> its Vietnamese label. <c>CheckInAt</c> and <c>CheckOutAt</c> are the
/// times recorded (null when none); <c>Minutes</c>, <c>Hours</c>, <c>Shifts</c> and <c>Amount</c> add up the jobs of the day; <c>PlanCodes</c> are the work-day plans the day's assignments belong to.
/// </summary>
public sealed record PayrollSlipDay(
    DateOnly Date, string Status, string StatusName, DateTimeOffset? CheckInAt, DateTimeOffset? CheckOutAt, int Minutes, decimal Hours, decimal Shifts, decimal Amount,
    IReadOnlyList<PayrollSlipDayJob> Jobs, string? RaftCodes, string? PlanCodes, string? Note);

/// <summary>A reason an employee's pay on a sheet is not whole yet, as data and as a sentence; <c>Kind</c> is as <see cref="NotReadyItem"/> (IncompleteAttendance, NoRate, NoShiftRate, NoSalarySetup) or BelowThreshold.</summary>
public sealed record PayrollWarning(string Kind, Guid EmployeeId, string EmployeeName, IReadOnlyList<DateOnly> Dates, string? JobName, string Message);

/// <summary>Builds the day by day explanation of a payslip (<see cref="Build"/>) and the warnings of an employee on a sheet (<see cref="WarningsOf"/>), from the same figures the pay is worked out from.</summary>
public static class PayrollSlipDays
{
    public static string NameOf(PayslipDayStatus status) => status switch
    {
        PayslipDayStatus.Paid => "Đủ vào-ra",
        PayslipDayStatus.BelowThreshold => "Dưới mức tính công",
        PayslipDayStatus.Incomplete => "Chấm công thiếu",
        PayslipDayStatus.NotCheckedIn => "Chưa chấm công",
        PayslipDayStatus.LeaveExcused => "Nghỉ có phép",
        PayslipDayStatus.LeaveUnexcused => "Nghỉ không phép",
        PayslipDayStatus.Unrated => "Chưa có đơn giá",
        PayslipDayStatus.NoSetup => "Chưa thiết lập lương",
        PayslipDayStatus.FixedSalary => "Lương cố định",
        _ => "Không có lịch",
    };

    /// <summary>
    /// Every day from <paramref name="from"/> to <paramref name="to"/> with its status. The pay of a day is the one <see cref="PayrollCalculator"/> gave (<paramref name="figures"/>); the other facts come from the same
    /// records: the attendance and the job periods of the day, the absences marked on the attendance sheet and the approved leave requests. A day with attendance beats a leave mark; a Staff employee with no salary setup in
    /// force on a day they worked or were assigned shows "Chưa thiết lập lương" (the pay is still worked out from the first setup).
    /// </summary>
    public static IReadOnlyList<PayrollSlipDay> Build(
        Employee employee, DateOnly from, DateOnly to, SlipFigures figures, PayrollWorkData data, IReadOnlyDictionary<Guid, string> raftCodes)
    {
        var records = data.Attendances.Where(a => a.EmployeeId == employee.Id).ToDictionary(a => a.Date);
        var periodsOf = data.Assignments.Where(a => a.EmployeeId == employee.Id).ToLookup(a => a.Date);
        var absences = (data.Absences ?? []).Where(a => a.EmployeeId == employee.Id).ToLookup(a => a.Date);
        var leaves = (data.Leaves ?? []).Where(l => l.EmployeeId == employee.Id).ToList();
        var paidOf = figures.Days.ToLookup(d => d.Date);
        var unratedOf = figures.UnratedDays.ToLookup(u => u.Day);
        var days = new List<PayrollSlipDay>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            records.TryGetValue(date, out var record);
            var periods = periodsOf[date].ToList();
            var attended = record is { CheckInAt: not null } or { CheckOutAt: not null };
            var planCodes = periods.Select(p => p.WorkDayPlan?.Code).OfType<string>().Distinct().Order().ToList() is { Count: > 0 } plans ? string.Join(", ", plans) : null;
            if (!attended && periods.Count == 0)
            {
                days.Add(Day(date, LeaveOf(absences[date], leaves, date) ?? PayslipDayStatus.NoSchedule, record, [], planCodes, null));
                continue;
            }

            if (!attended)
            {
                days.Add(Day(date, LeaveOf(absences[date], leaves, date) ?? PayslipDayStatus.NotCheckedIn, record, [], planCodes, null));
                continue;
            }

            var kind = KindOn(employee, date);
            var jobs = new List<PayrollSlipDayJob>();
            PayslipDayStatus status;
            if (record!.IsComplete)
            {
                var day = WorkHoursCalculator.Calculate(record.CheckInAt, record.CheckOutAt, periods, AttendanceSettingsVersion.EffectiveOn(data.Settings, date));
                foreach (var job in day.Jobs.Where(j => j.Minutes > 0))
                {
                    var name = data.JobTypes.GetValueOrDefault(job.JobTypeId)?.Name ?? string.Empty;
                    var codes = RaftCodesOf(day, job.JobTypeId, raftCodes);
                    if (paidOf[date].FirstOrDefault(p => p.JobTypeId == job.JobTypeId) is { } paid)
                    {
                        jobs.Add(new PayrollSlipDayJob(name, paid.Kind, paid.Minutes, PayrollCalculator.HoursOf(paid.Minutes), paid.Shifts, paid.Rate, paid.Amount, false, codes));
                    }
                    else
                    {
                        var unrated = unratedOf[date].FirstOrDefault(u => u.JobName == name);
                        var jobKind = unrated?.Kind ?? kind ?? PayLineKind.Shift;
                        var shifts = jobKind == PayLineKind.Hourly ? 0 : AttendanceSettingsVersion.ShiftsOf(AttendanceSettingsVersion.EffectiveOn(data.Settings, date), job.Minutes);
                        jobs.Add(new PayrollSlipDayJob(name, jobKind, job.Minutes, PayrollCalculator.HoursOf(job.Minutes), shifts, 0, 0, unrated is not null, codes));
                    }
                }

                status = kind is null ? PayslipDayStatus.FixedSalary
                    : jobs.Any(j => j.Unrated) ? PayslipDayStatus.Unrated
                    : jobs.Any(j => j.Amount > 0 || j.Rate > 0) ? PayslipDayStatus.Paid
                    : PayslipDayStatus.BelowThreshold;
            }
            else
            {
                // Only the check-in or only the check-out: no hours count; for a fixed salary that pays no shifts it does not matter.
                status = kind is null ? PayslipDayStatus.FixedSalary : PayslipDayStatus.Incomplete;
            }

            // A day that was paid stays paid: the first setup the Owner entered pays work done before it, and the sheet warns about the missing setup on its own.
            if (status != PayslipDayStatus.Paid && IsMissingSetupOn(employee, date))
            {
                status = PayslipDayStatus.NoSetup;
            }

            days.Add(Day(date, status, record, jobs, planCodes, null));
        }

        return days;
    }

    /// <summary>The reasons the pay of the employee on a sheet is not whole yet: attendance missing a time, work without a rate (one per job type and kind), no salary setup.</summary>
    public static IReadOnlyList<PayrollWarning> WarningsOf(SlipFigures f)
    {
        var name = f.Employee.FullName;
        var warnings = new List<PayrollWarning>();
        if (f.IncompleteDays.Count > 0)
        {
            warnings.Add(new PayrollWarning("IncompleteAttendance", f.Employee.Id, name, f.IncompleteDays, null, $"{name}: thiếu giờ vào hoặc giờ ra ngày {DatesText(f.IncompleteDays)}"));
        }

        foreach (var group in f.UnratedDays.GroupBy(u => (u.JobName, Shift: u.Kind != PayLineKind.Hourly)))
        {
            var dates = group.Select(u => u.Day).Distinct().Order().ToList();
            warnings.Add(new PayrollWarning(
                group.Key.Shift ? "NoShiftRate" : "NoRate", f.Employee.Id, name, dates, group.Key.JobName,
                $"{name}: {(group.Key.Shift ? "ca" : "giờ")} làm \"{group.Key.JobName}\" chưa có đơn giá {(group.Key.Shift ? "công" : "giờ")} (ngày {DatesText(dates)})"));
        }

        if (f.MissingSetup)
        {
            warnings.Add(new PayrollWarning("NoSalarySetup", f.Employee.Id, name, [], null, $"{name}: Chưa thiết lập lương"));
        }

        return warnings;
    }

    /// <summary>Up to five dates as dd/MM, then "và n ngày khác".</summary>
    public static string DatesText(IReadOnlyList<DateOnly> dates) =>
        string.Join(", ", dates.Take(5).Select(PayrollMessages.ShortDate)) + (dates.Count > 5 ? $" và {dates.Count - 5} ngày khác" : string.Empty);

    private static PayrollSlipDay Day(DateOnly date, PayslipDayStatus status, Attendance? record, IReadOnlyList<PayrollSlipDayJob> jobs, string? planCodes, string? note)
    {
        var minutes = jobs.Sum(j => j.Minutes);
        var raftCodes = jobs.Select(j => j.RaftCodes).OfType<string>().SelectMany(c => c.Split(", ")).Distinct().Order().ToList();
        return new PayrollSlipDay(
            date, status.ToString(), NameOf(status), record?.CheckInAt, record?.CheckOutAt, minutes, PayrollCalculator.HoursOf(minutes), jobs.Sum(j => j.Shifts), jobs.Sum(j => j.Amount), jobs,
            raftCodes.Count == 0 ? null : string.Join(", ", raftCodes), planCodes, note);
    }

    /// <summary>The leave of a day with no attendance: excused or unexcused by the mark on the attendance sheet, excused for an approved leave request; null when there is none.</summary>
    private static PayslipDayStatus? LeaveOf(IEnumerable<AttendanceAbsence> marked, IReadOnlyList<EmployeeRequest> leaves, DateOnly date)
    {
        var absences = marked.ToList();
        if (absences.Count > 0)
        {
            return absences.Any(a => a.Kind == AbsenceKind.Unexcused) && !absences.Any(a => a.Kind == AbsenceKind.Excused) ? PayslipDayStatus.LeaveUnexcused : PayslipDayStatus.LeaveExcused;
        }

        return leaves.Any(l => l.FromDate <= date && l.ToDate >= date) ? PayslipDayStatus.LeaveExcused : null;
    }

    /// <summary>How the work of the day is paid: by the setup that pays it (<see cref="SalaryPlan.PayingSetupOn"/>); null when attendance pays nothing (a fixed salary without field shifts).</summary>
    private static PayLineKind? KindOn(Employee employee, DateOnly day)
    {
        var setup = SalaryPlan.PayingSetupOn(employee, day);
        return (setup?.Type ?? EmployeeSalarySetup.DefaultFor(WorkRules.TypeOn(employee, day))) switch
        {
            SalaryType.PerShift => PayLineKind.Shift,
            SalaryType.Hourly => PayLineKind.Hourly,
            SalaryType.FixedMonthly when setup is { PayFieldShifts: true } => PayLineKind.FieldShift,
            _ => null,
        };
    }

    private static bool IsMissingSetupOn(Employee employee, DateOnly day) =>
        EmployeeSalarySetup.EffectiveOn(employee.SalarySetups, day) is null && WorkRules.TypeOn(employee, day) == EmployeeType.Staff;

    private static string? RaftCodesOf(DayHours day, Guid jobTypeId, IReadOnlyDictionary<Guid, string> raftCodes)
    {
        var ids = day.Periods.Where(p => p.JobTypeId == jobTypeId && p.RaftId is not null).Select(p => p.RaftId!.Value).Distinct().ToList();
        return ids.Count == 0 ? null : string.Join(", ", ids.Select(id => raftCodes.GetValueOrDefault(id, string.Empty)).Where(c => c.Length > 0).Order());
    }
}
