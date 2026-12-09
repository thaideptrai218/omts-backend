using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Workforce;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Application.UnitTests.Features.Authorization;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// A harvest lot recorded from the line of a harvest plan completes the work-day plan of that line, and the shift on that plan ends on the same save (owner decision of 09/12/2026): the people
/// still checked in on the plan are checked out, nobody is refused, and a person whose open shift is on another plan of the day stays checked in there.
/// </summary>
public sealed class PlanShiftEndTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 11, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateOnly Today = new(2026, 12, 9);
    private static readonly RecordRef Lot = new("HarvestLot", Guid.NewGuid(), "KV01-B01-20261209", null);

    private sealed class World
    {
        public FarmingZone Zone { get; } = new() { Code = "KV01", StatusId = StatusIds.Usage.InUse };
        public Employee An { get; } = new() { Code = "NV001", FullName = "An", StatusId = StatusIds.Employee.Working };
        public Employee Binh { get; } = new() { Code = "NV002", FullName = "Bình", StatusId = StatusIds.Employee.Working };
        public JobType Job { get; } = new() { Name = "Thu hoạch", StatusId = StatusIds.Usage.InUse, PlanKind = WorkDayPlanKind.Harvest };
        public AssignmentStore Store { get; }
        public WorkDayPlan Plan { get; }
        public WorkDayPlan OtherPlan { get; }
        public List<Payroll> Payrolls { get; } = [];

        public World()
        {
            Store = new([An, Binh], [], Job);
            Plan = PlanOf("KNL000001");
            OtherPlan = PlanOf("KNL000002");
            foreach (var employee in new[] { An, Binh })
            {
                var assignment = new WorkAssignment { EmployeeId = employee.Id, Date = Today, ZoneId = Zone.Id, JobTypeId = Job.Id, WorkDayPlanId = Plan.Id };
                Store.Add(assignment);
                Plan.Members.Add(new WorkDayPlanMember { Plan = Plan, PlanId = Plan.Id, Employee = employee, EmployeeId = employee.Id, State = WorkDayMemberState.Accepted, WorkAssignmentId = assignment.Id });
            }
        }

        private WorkDayPlan PlanOf(string code)
        {
            var account = new Account { DisplayName = "Quản lý vùng" };
            return new WorkDayPlan
            {
                Code = code, Kind = WorkDayPlanKind.Harvest, WorkDate = Today, ZoneId = Zone.Id, Zone = Zone, RequiredPeople = 2,
                ResponsibleAccountId = account.Id, ResponsibleAccount = account, CreatorAccount = account, Status = WorkDayPlanStatus.Completed,
            };
        }

        public Attendance CheckedIn(Employee employee, DateTimeOffset at, WorkDayPlan? on)
        {
            var record = new Attendance { EmployeeId = employee.Id, Date = Today, CheckInAt = at, SessionPlanId = on?.Id };
            Store.Add(record);
            return record;
        }

        public Task EndAsync()
        {
            var user = new FakeCurrentUser(Guid.NewGuid());
            var clock = new FixedTimeProvider(Now);
            var uow = StubProxy.Create<IUnitOfWork>(h => { h["MarkChanged"] = _ => null; h["ExpectRowVersion"] = _ => null; });
            var audit = new AuditLogService(new FakeAuditEventRepository(), user, new FakeStatusCatalog(), clock);
            var crew = new RecordCrewAttendance(
                Store, Store, StubProxy.Create<IAttendanceSettingsRepository>(h => h["ListAsync"] = _ => (IReadOnlyList<AttendanceSettingsVersion>)new List<AttendanceSettingsVersion>()),
                StubProxy.Create<IWorkEmployeeReader>(h => h["GetForWorkAsync"] = _ => (IReadOnlyList<Employee>)new List<Employee> { An, Binh }), ZoneAccessKit.Guard(ZoneAccessKit.Owner()), audit,
                new PayPeriodLock(StubProxy.Create<IPayrollRepository>(h => h["ListEndingOnOrAfterAsync"] = _ => (IReadOnlyList<Payroll>)Payrolls), new FakeStatusCatalog(), uow), uow, user, clock);
            return crew.EndPlanShiftsAsync(Plan, [An, Binh], Lot, default);
        }
    }

    [Fact]
    public async Task The_people_still_checked_in_on_the_plan_are_checked_out_now_by_hand_with_the_lot_in_the_reason()
    {
        var w = new World();
        var an = w.CheckedIn(w.An, Now.AddHours(-4), w.Plan);
        var binh = w.CheckedIn(w.Binh, Now.AddHours(-3), w.Plan);

        await w.EndAsync();

        Assert.Equal((Now, AttendanceMethod.Manual), (an.CheckOutAt!.Value, an.CheckOutMethod!.Value));
        Assert.Equal(Now, binh.CheckOutAt);
        Assert.Contains("KV01-B01-20261209", an.CheckOutReason);
    }

    [Fact]
    public async Task A_person_who_never_checked_in_gets_no_time_and_one_already_out_keeps_the_time()
    {
        var w = new World();
        var out1 = Now.AddHours(-1);
        var binh = w.CheckedIn(w.Binh, Now.AddHours(-3), w.Plan);
        binh.CheckOutAt = out1;

        await w.EndAsync();

        Assert.DoesNotContain(w.Store.Attendance, a => a.EmployeeId == w.An.Id);
        Assert.Equal(out1, binh.CheckOutAt);
    }

    [Fact]
    public async Task A_person_whose_open_shift_is_on_another_plan_of_the_day_stays_checked_in_there()
    {
        var w = new World();
        var elsewhere = w.CheckedIn(w.An, Now.AddHours(-1), w.OtherPlan);

        await w.EndAsync();

        Assert.Null(elsewhere.CheckOutAt);
    }

    [Fact]
    public async Task A_check_in_that_names_no_plan_is_on_the_latest_job_period_of_the_day()
    {
        var w = new World();
        var record = w.CheckedIn(w.An, Now.AddHours(-2), on: null);

        await w.EndAsync();

        Assert.Equal(Now, record.CheckOutAt);
    }

    [Fact]
    public async Task A_shift_forgotten_longer_than_the_longest_shift_or_in_a_locked_pay_period_is_left_open()
    {
        var forgotten = new World();
        var old = forgotten.CheckedIn(forgotten.An, Now.AddHours(-30), forgotten.Plan);
        var locked = new World();
        var inLocked = locked.CheckedIn(locked.An, Now.AddHours(-2), locked.Plan);
        locked.Payrolls.Add(new Payroll { PeriodStart = Today.AddDays(-8), PeriodEnd = Today, StatusId = StatusIds.Payroll.Finalized });

        await forgotten.EndAsync();
        await locked.EndAsync();

        Assert.Null(old.CheckOutAt);
        Assert.Null(inLocked.CheckOutAt);
    }
}
