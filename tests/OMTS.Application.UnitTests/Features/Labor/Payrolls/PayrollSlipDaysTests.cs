using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Labor.Payrolls;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Labor.Payrolls;

/// <summary>
/// The payslip explains every day of the period (owner decision of 01/12/2026): paid, below the first row of the công table, a time missing, assigned and not checked in, leave with or without permission, work with no
/// rate, no salary setup, or nothing at all. The sheet warns per employee, and a sheet nobody can be paid on says per employee why.
/// </summary>
public sealed class PayrollSlipDaysTests
{
    private static readonly DateOnly Start = new(2026, 9, 1);
    private static readonly DateOnly End = new(2026, 9, 7);
    private static readonly DateOnly Long = new(2026, 1, 1);
    private static readonly Guid RaftId = Guid.NewGuid();
    private static readonly IReadOnlyDictionary<Guid, string> Rafts = new Dictionary<Guid, string>();

    private static DateOnly Day(int d) => new(2026, 9, d);

    private static DateTimeOffset At(DateOnly day, string time) => new(day.ToDateTime(TimeOnly.Parse(time)), TimeSpan.FromHours(7));

    private static JobType ShiftJob(string name, decimal? rate)
    {
        var job = new JobType { Name = name };
        if (rate is { } amount)
        {
            job.ShiftRates.Add(new ShiftRate { JobTypeId = job.Id, Amount = amount, EffectiveFrom = Long });
        }

        return job;
    }

    private static Employee Seasonal(string name, SalaryType type = SalaryType.PerShift)
    {
        var employee = new Employee { FullName = name };
        employee.SalarySetups.Add(new EmployeeSalarySetup { EmployeeId = employee.Id, Type = type, EffectiveFrom = Long });
        return employee;
    }

    private static Attendance Attended(Employee e, int day, string? checkIn, string? checkOut) => new()
    {
        EmployeeId = e.Id, Date = Day(day), CheckInAt = checkIn is null ? null : At(Day(day), checkIn), CheckOutAt = checkOut is null ? null : At(Day(day), checkOut),
    };

    private static WorkAssignment Assigned(Employee e, int day, JobType job) => new() { EmployeeId = e.Id, Date = Day(day), JobTypeId = job.Id, RaftId = RaftId };

    private static AttendanceSettingsVersion Settings()
    {
        var settings = new AttendanceSettingsVersion { EffectiveFrom = Long };
        settings.Tiers.Add(new AttendanceTier { FromMinutes = 120, ToMinutes = 360, Shifts = 0.5m });
        settings.Tiers.Add(new AttendanceTier { FromMinutes = 360, ToMinutes = null, Shifts = 1m });
        return settings;
    }

    private static (SlipFigures Figures, PayrollWorkData Data, IReadOnlyList<PayrollSlipDay> Days) Slip(
        Employee employee, IEnumerable<Attendance> attendances, IEnumerable<WorkAssignment> assignments, JobType[] jobs,
        IEnumerable<AttendanceAbsence>? absences = null, IEnumerable<EmployeeRequest>? leaves = null)
    {
        var data = new PayrollWorkData([employee], attendances.ToList(), assignments.ToList(), [Settings()], jobs.ToDictionary(j => j.Id), absences?.ToList(), leaves?.ToList());
        var figures = PayrollCalculator.Calculate(employee, Start, End, PayrollPeriodType.Custom, data);
        return (figures, data, PayrollSlipDays.Build(employee, Start, End, figures, data, Rafts));
    }

    [Fact]
    public void Every_day_of_the_period_is_there_and_a_day_with_nothing_is_no_schedule()
    {
        var worker = Seasonal("Phúc");
        var harvest = ShiftJob("Thu hoạch", 300_000);

        var (_, _, days) = Slip(worker, [Attended(worker, 2, "07:00", "15:00")], [Assigned(worker, 2, harvest)], [harvest]);

        Assert.Equal(7, days.Count);
        Assert.Equal(Enumerable.Range(1, 7).Select(Day), days.Select(d => d.Date));
        Assert.Equal("Paid", days[1].Status);
        Assert.All(days.Where(d => d.Date != Day(2)), d => Assert.Equal(("NoSchedule", "Không có lịch"), (d.Status, d.StatusName)));
    }

    [Fact]
    public void A_paid_day_shows_the_times_the_job_the_shifts_the_rate_and_the_amount()
    {
        var worker = Seasonal("Phúc");
        var harvest = ShiftJob("Thu hoạch", 300_000);

        var (_, _, days) = Slip(worker, [Attended(worker, 2, "07:00", "15:00")], [Assigned(worker, 2, harvest)], [harvest]);

        var paid = days[1];
        Assert.Equal(("Paid", "Đủ vào-ra"), (paid.Status, paid.StatusName));
        Assert.Equal((At(Day(2), "07:00"), At(Day(2), "15:00"), 480), (paid.CheckInAt, paid.CheckOutAt, paid.Minutes));
        var job = Assert.Single(paid.Jobs);
        Assert.Equal(("Thu hoạch", PayLineKind.Shift, 1m, 300_000m, 300_000m, false), (job.JobName, job.Kind, job.Shifts, job.Rate, job.Amount, job.Unrated));
        Assert.Equal(300_000m, paid.Amount);
    }

    [Fact]
    public void Hours_below_the_first_row_of_the_table_are_below_the_threshold_and_a_missing_time_is_incomplete()
    {
        var worker = Seasonal("Phúc");
        var harvest = ShiftJob("Thu hoạch", 300_000);

        var (_, _, days) = Slip(
            worker, [Attended(worker, 2, "07:00", "08:00"), Attended(worker, 3, "07:00", null)], [Assigned(worker, 2, harvest), Assigned(worker, 3, harvest)], [harvest]);

        Assert.Equal(("BelowThreshold", 60, 0m), (days[1].Status, days[1].Minutes, days[1].Amount));
        Assert.Equal(("Incomplete", "Chấm công thiếu"), (days[2].Status, days[2].StatusName));
        Assert.Equal(At(Day(3), "07:00"), days[2].CheckInAt);
        Assert.Null(days[2].CheckOutAt);
    }

    [Fact]
    public void A_day_with_an_assignment_and_no_attendance_is_not_checked_in()
    {
        var worker = Seasonal("Phúc");
        var harvest = ShiftJob("Thu hoạch", 300_000);

        var (_, _, days) = Slip(worker, [], [Assigned(worker, 4, harvest)], [harvest]);

        Assert.Equal(("NotCheckedIn", "Chưa chấm công"), (days[3].Status, days[3].StatusName));
    }

    [Fact]
    public void Leave_is_excused_or_not_by_the_mark_on_the_sheet_and_an_approved_request_is_excused()
    {
        var worker = Seasonal("Phúc");
        var harvest = ShiftJob("Thu hoạch", 300_000);
        var absences = new[]
        {
            new AttendanceAbsence { EmployeeId = worker.Id, Date = Day(2), Kind = AbsenceKind.Excused },
            new AttendanceAbsence { EmployeeId = worker.Id, Date = Day(3), Kind = AbsenceKind.Unexcused },
        };
        var leave = new EmployeeRequest { EmployeeId = worker.Id, Type = EmployeeRequestType.Leave, FromDate = Day(5), ToDate = Day(6) };

        var (_, _, days) = Slip(worker, [], [Assigned(worker, 3, harvest)], [harvest], absences, [leave]);

        Assert.Equal(["LeaveExcused", "LeaveUnexcused", "LeaveExcused", "LeaveExcused"], new[] { days[1], days[2], days[4], days[5] }.Select(d => d.Status));
        Assert.Equal("Nghỉ không phép", days[2].StatusName);
    }

    [Fact]
    public void Work_with_no_rate_is_unrated_and_names_the_job_and_a_staff_employee_with_no_setup_is_flagged()
    {
        var worker = Seasonal("Phúc");
        var harvest = ShiftJob("Thu hoạch", null);

        var (figures, _, days) = Slip(worker, [Attended(worker, 2, "07:00", "15:00")], [Assigned(worker, 2, harvest)], [harvest]);

        Assert.Equal(("Unrated", "Chưa có đơn giá"), (days[1].Status, days[1].StatusName));
        var job = Assert.Single(days[1].Jobs);
        Assert.True(job.Unrated);
        Assert.Equal((0m, 0m), (job.Rate, job.Amount));
        Assert.Equal(1m, job.Shifts);
        Assert.Equal(["NoShiftRate"], PayrollSlipDays.WarningsOf(figures).Select(w => w.Kind));

        var staff = new Employee { FullName = "Hà" };
        staff.TypePeriods.Add(new EmployeeTypePeriod { EmployeeId = staff.Id, Type = EmployeeType.Staff, EffectiveFrom = Long });
        var good = ShiftJob("Thu hoạch", 300_000);
        var (staffFigures, _, staffDays) = Slip(staff, [Attended(staff, 2, "07:00", "15:00")], [Assigned(staff, 2, good)], [good]);
        Assert.Equal("NoSetup", staffDays[1].Status);
        Assert.Equal(["NoSalarySetup"], PayrollSlipDays.WarningsOf(staffFigures).Select(w => w.Kind));
    }

    [Fact]
    public void A_day_that_was_paid_stays_paid_though_the_salary_setup_starts_after_it()
    {
        var staff = new Employee { FullName = "Hà" };
        staff.TypePeriods.Add(new EmployeeTypePeriod { EmployeeId = staff.Id, Type = EmployeeType.Staff, EffectiveFrom = Long });
        staff.SalarySetups.Add(new EmployeeSalarySetup { EmployeeId = staff.Id, Type = SalaryType.PerShift, EffectiveFrom = Day(5) });
        var job = ShiftJob("Thu hoạch", 300_000);

        var (figures, _, days) = Slip(staff, [Attended(staff, 2, "07:00", "15:00"), Attended(staff, 6, "07:00", "15:00")], [Assigned(staff, 2, job), Assigned(staff, 6, job)], [job]);

        // The first setup pays the work done before it, so the day is paid; the sheet still warns that the setup is missing for that period.
        Assert.Equal(("Paid", 300_000m), (days[1].Status, days[1].Amount));
        Assert.Equal("Paid", days[5].Status);
        Assert.Equal(["NoSalarySetup"], PayrollSlipDays.WarningsOf(figures).Select(w => w.Kind));
    }

    [Fact]
    public void The_warnings_name_the_job_and_the_dates_one_per_job_and_kind()
    {
        var worker = Seasonal("Dinh Cong Thai");
        var harvest = ShiftJob("Thu hoạch", null);
        var hanging = ShiftJob("Treo giống", null);

        var (figures, _, _) = Slip(
            worker, [Attended(worker, 2, "07:00", "15:00"), Attended(worker, 3, "07:00", "15:00"), Attended(worker, 4, "07:00", null)],
            [Assigned(worker, 2, harvest), Assigned(worker, 3, hanging), Assigned(worker, 4, harvest)], [harvest, hanging]);

        var warnings = PayrollSlipDays.WarningsOf(figures);

        Assert.Equal(3, warnings.Count);
        var thuHoach = warnings.Single(w => w.JobName == "Thu hoạch");
        Assert.Equal("NoShiftRate", thuHoach.Kind);
        Assert.Equal([Day(2)], thuHoach.Dates);
        Assert.Contains("chưa có đơn giá công", thuHoach.Message);
        Assert.Contains("02/09", thuHoach.Message);
        Assert.Equal([Day(4)], warnings.Single(w => w.Kind == "IncompleteAttendance").Dates);
    }

    [Fact]
    public void A_sheet_nobody_is_paid_on_says_per_employee_why()
    {
        var worker = Seasonal("Dinh Cong Thai");
        var harvest = ShiftJob("Thu hoạch", null);
        var hanging = ShiftJob("Treo giống", null);
        var other = Seasonal("Hà");
        var data = new PayrollWorkData(
            [worker, other],
            [Attended(worker, 2, "07:00", "15:00"), Attended(worker, 3, "07:00", "15:00"), Attended(worker, 4, "07:00", "15:00"), Attended(worker, 5, "07:00", "15:00"), Attended(other, 2, "07:00", null)],
            [Assigned(worker, 2, harvest), Assigned(worker, 3, harvest), Assigned(worker, 4, hanging), Assigned(worker, 5, hanging)],
            [Settings()], new[] { harvest, hanging }.ToDictionary(j => j.Id));
        var figures = new[] { worker, other }.Select(e => PayrollCalculator.Calculate(e, Start, End, PayrollPeriodType.Custom, data)).ToList();
        Assert.DoesNotContain(figures, f => f.OnSheet);

        var error = PayrollService.NobodyOnSheet(figures, data);

        Assert.Equal(ErrorKind.Validation, error.Kind);
        var hint = (string)error.Details!["hint"]!;
        Assert.Contains("Dinh Cong Thai: 4 ngày công nhưng Thu hoạch, Treo giống chưa có đơn giá công (lương Theo công)", hint);
        Assert.Contains("Hà: 1 ngày chấm công thiếu giờ vào hoặc ra (02/09)", hint);
        Assert.DoesNotContain("chưa có nhân viên nào có lương hoặc giờ công.", hint.Replace("Kỳ này chưa có nhân viên nào có lương:", string.Empty));
        Assert.IsAssignableFrom<IReadOnlyList<PayrollWarning>>(error.Details["items"]);
    }

    [Fact]
    public void With_no_records_at_all_the_old_sentence_stays()
    {
        var error = PayrollService.NobodyOnSheet([], new PayrollWorkData([], [], [], [], new Dictionary<Guid, JobType>()));

        Assert.Equal("Kỳ này chưa có nhân viên nào có lương hoặc giờ công.", error.Details!["hint"]);
    }
}
