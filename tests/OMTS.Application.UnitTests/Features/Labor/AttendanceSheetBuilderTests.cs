using OMTS.Application.Features.Labor.AttendanceSheet;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Labor;

/// <summary>The cards, statuses and công of the attendance sheet: the day is worked out as payroll works it out and shared between the plans of the day.</summary>
public sealed class AttendanceSheetBuilderTests
{
    private static readonly DateOnly Day = new(2026, 11, 20);
    private static readonly Guid Harvest = Guid.NewGuid();
    private static readonly Guid Nursery = Guid.NewGuid();
    private static readonly Employee Worker = new() { FullName = "Nguyễn Văn A", Code = "NV001" };

    private static DateTimeOffset At(string time, DateOnly? day = null) => new((day ?? Day).ToDateTime(TimeOnly.Parse(time)), TimeSpan.FromHours(7));

    private static WorkDayPlan Plan(string code, Guid jobType, string? start = "07:00", DateOnly? day = null) => new()
    {
        Code = code, WorkDate = day ?? Day, ZoneId = Guid.NewGuid(), JobTypeId = jobType, JobType = new JobType { Name = jobType == Harvest ? "Thu hoạch" : "Ươm giống" },
        StartsAt = start is null ? null : At(start, day),
    };

    private static WorkDayPlanMember Member(WorkDayPlan plan) => new() { PlanId = plan.Id, Plan = plan, EmployeeId = Worker.Id, Employee = Worker, State = WorkDayMemberState.Accepted };

    private static WorkAssignment Period(WorkDayPlan plan, string? startsAt = null) => new()
    {
        EmployeeId = Worker.Id, Date = plan.WorkDate, JobTypeId = plan.JobTypeId!.Value, JobType = plan.JobType!, WorkDayPlanId = plan.Id, WorkDayPlan = plan, ZoneId = plan.ZoneId,
        StartsAt = startsAt is null ? null : At(startsAt, plan.WorkDate),
    };

    private static Attendance Record(string? checkIn, string? checkOut, DateOnly? day = null) => new()
    {
        EmployeeId = Worker.Id, Date = day ?? Day, CheckInAt = checkIn is null ? null : At(checkIn, day), CheckOutAt = checkOut is null ? null : At(checkOut, day),
    };

    private static SheetEmployee BuildOne(
        IReadOnlyList<WorkDayPlan> plans, IReadOnlyList<WorkAssignment> periods, IReadOnlyList<Attendance> records, string now, IReadOnlyList<AttendanceAbsence>? absences = null,
        IReadOnlyList<EmployeeRequest>? leaves = null) =>
        AttendanceSheetBuilder.Build(
            new SheetData([Worker], records, periods, plans.Select(Member).ToList(), absences ?? [], leaves ?? [], []), Day, Day, At(now, Day.AddDays(1))).Single();

    [Fact]
    public void A_plan_with_both_times_is_complete_and_counts_the_cong_of_its_hours()
    {
        var plan = Plan("KNL000001", Harvest);
        var sheet = BuildOne([plan], [Period(plan)], [Record("07:00", "11:00")], "08:00");

        var card = sheet.Days.Single().Cards.Single();
        Assert.Equal(SheetStatus.Complete, card.Status);
        Assert.Equal("KNL000001", card.PlanCode);
        Assert.Equal(240, card.Minutes);
        Assert.Equal(AttendanceSettingsVersion.ShiftsOf(null, 240), card.Cong);
        Assert.Equal(card.Cong, sheet.Cong);
        Assert.Equal(240, sheet.Minutes);
        Assert.Equal(4m, sheet.Hours);
    }

    [Fact]
    public void A_check_in_without_a_check_out_is_missing_and_counts_nothing()
    {
        var plan = Plan("KNL000001", Harvest);
        var sheet = BuildOne([plan], [Period(plan)], [Record("07:00", null)], "08:00");

        Assert.Equal(SheetStatus.Missing, sheet.Days.Single().Cards.Single().Status);
        Assert.Equal(0, sheet.Cong);
        Assert.Equal(0, sheet.Minutes);
    }

    [Fact]
    public void A_plan_that_started_with_nobody_checked_in_is_not_checked_and_a_future_one_is_upcoming()
    {
        var plan = Plan("KNL000001", Harvest);
        var future = Plan("KNL000002", Harvest, "07:00", Day.AddDays(1));
        var members = new[] { Member(plan), Member(future) };
        var sheet = AttendanceSheetBuilder.Build(new SheetData([Worker], [], [], members, [], [], []), Day, Day.AddDays(1), At("09:00", Day)).Single();

        Assert.Equal(SheetStatus.NotChecked, sheet.Days[0].Cards.Single().Status);
        Assert.Equal(SheetStatus.Upcoming, sheet.Days[1].Cards.Single().Status);
        Assert.Equal(SheetStatus.NotChecked, sheet.Days[0].Status);
    }

    [Fact]
    public void Today_before_the_planned_start_is_upcoming()
    {
        var plan = Plan("KNL000001", Harvest, "13:00");
        var sheet = AttendanceSheetBuilder.Build(new SheetData([Worker], [], [], [Member(plan)], [], [], []), Day, Day, At("09:00")).Single();

        Assert.Equal(SheetStatus.Upcoming, sheet.Days.Single().Cards.Single().Status);
    }

    [Fact]
    public void An_absence_mark_shows_the_kind_the_reason_and_the_substitute()
    {
        var plan = Plan("KNL000001", Harvest);
        var substitute = new Employee { FullName = "Trần B" };
        var mark = new AttendanceAbsence
        {
            EmployeeId = Worker.Id, Date = Day, WorkDayPlanId = plan.Id, Kind = AbsenceKind.Unexcused, Reason = "Ốm", SubstituteEmployeeId = substitute.Id, Substitute = substitute,
        };
        var card = BuildOne([plan], [Period(plan)], [], "08:00", [mark]).Days.Single().Cards.Single();

        Assert.Equal(SheetStatus.UnexcusedLeave, card.Status);
        Assert.Equal("Ốm", card.AbsenceReason);
        Assert.Equal("Trần B", card.SubstituteName);
        Assert.False(card.FromRequest);
    }

    [Fact]
    public void Approved_leave_marks_the_day_as_excused_without_any_plan()
    {
        var leave = new EmployeeRequest { EmployeeId = Worker.Id, Type = EmployeeRequestType.Leave, FromDate = Day.AddDays(-1), ToDate = Day.AddDays(1) };
        var card = BuildOne([], [], [], "08:00", leaves: [leave]).Days.Single().Cards.Single();

        Assert.Equal(SheetStatus.ExcusedLeave, card.Status);
        Assert.True(card.FromRequest);
        Assert.Null(card.PlanId);
    }

    [Fact]
    public void Attendance_without_a_plan_is_one_card_of_the_day()
    {
        var sheet = BuildOne([], [], [Record("07:00", "16:00")], "18:00");

        var card = sheet.Days.Single().Cards.Single();
        Assert.Null(card.PlanId);
        Assert.Equal(SheetStatus.Complete, card.Status);
    }

    [Fact]
    public void The_hours_of_a_day_on_two_plans_are_shared_and_add_up_to_the_cong_of_the_day()
    {
        var morning = Plan("KNL000001", Harvest);
        var afternoon = Plan("KNL000002", Nursery, "13:00");
        var periods = new[] { Period(morning), Period(afternoon, "13:00") };
        var sheet = BuildOne([morning, afternoon], periods, [Record("07:00", "17:00")], "18:00");

        var cards = sheet.Days.Single().Cards;
        Assert.Equal(2, cards.Count);
        var first = cards.Single(c => c.PlanCode == "KNL000001");
        var second = cards.Single(c => c.PlanCode == "KNL000002");
        Assert.Equal(At("07:00"), first.CheckInAt);
        Assert.Equal(At("13:00"), first.CheckOutAt);
        Assert.Equal(At("13:00"), second.CheckInAt);
        Assert.Equal(At("17:00"), second.CheckOutAt);
        Assert.Equal(360, first.Minutes);
        Assert.Equal(240, second.Minutes);
        // Each job type is counted on its own hours, as payroll does: 6 h of one and 4 h of the other.
        var expected = AttendanceSettingsVersion.ShiftsOf(null, 360) + AttendanceSettingsVersion.ShiftsOf(null, 240);
        Assert.Equal(expected, sheet.Cong);
        Assert.Equal(sheet.Cong, first.Cong + second.Cong);
        Assert.Equal(600, sheet.Minutes);
    }

    [Fact]
    public void A_plan_the_employee_was_not_confirmed_on_has_no_card()
    {
        var plan = Plan("KNL000001", Harvest);
        var invited = new WorkDayPlanMember { PlanId = plan.Id, Plan = plan, EmployeeId = Worker.Id, Employee = Worker, State = WorkDayMemberState.Invited };
        var data = new SheetData([Worker], [], [], [invited], [], [], []);

        Assert.Empty(AttendanceSheetBuilder.Build(data, Day, Day, At("09:00")).Single().Days);
    }
}
