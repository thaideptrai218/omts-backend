using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// The attendance of a person on work-day plans (owner decisions of 01/12/2026): the code of a plan opens once its team is locked ("Đã chốt") and a short plan is never refused for that alone; a person who has not
/// checked out of one plan cannot check in on another the same day, and one who has starts a new session on the next plan.
/// </summary>
public sealed class PlanAttendanceSessionTests
{
    // Business day 18/11/2026, 09:00 (UTC+7); the plans are today.
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 6, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateOnly Today = new(2026, 11, 18);

    private sealed class Catalog : IStatusCatalog
    {
        public string CodeOf(int statusId) => $"S{statusId}";

        public string DisplayNameOf(int statusId) => $"Status {statusId}";
    }

    private sealed class World
    {
        public FarmingZone Zone { get; } = new() { Code = "KV01", StatusId = StatusIds.Usage.InUse };
        public Raft Raft { get; }
        public Employee Lan { get; } = new() { Code = "NV001", FullName = "Lan", StatusId = StatusIds.Employee.Working, AccountId = Guid.NewGuid() };
        public JobType Job { get; } = new() { Name = "Việc thả giống", StatusId = StatusIds.Usage.InUse, PlanKind = WorkDayPlanKind.Seeding };
        public AssignmentStore Store { get; }
        public MutableTimeProvider Clock { get; } = new(Start);
        public WorkDayPlan Morning { get; }
        public WorkDayPlan Afternoon { get; }
        public Dictionary<string, PlanAttendanceCodeContent> Codes { get; } = [];
        public FakeAuditEventRepository Audit { get; } = new();
        public int Saves { get; private set; }

        public World()
        {
            Raft = new Raft { Code = "B01", ZoneId = Zone.Id, Zone = Zone, StatusId = StatusIds.Usage.InUse };
            Store = new([Lan], [Raft], Job);
            Morning = Plan("KNL000001", 6, 10);
            Afternoon = Plan("KNL000002", 14, 17);
        }

        private WorkDayPlan Plan(string code, int from, int to)
        {
            var account = new Account { DisplayName = "Quản lý vùng" };
            return new WorkDayPlan
            {
                Code = code, Kind = WorkDayPlanKind.Seeding, WorkDate = Today, ZoneId = Zone.Id, Zone = Zone, RaftId = Raft.Id, Raft = Raft, RequiredPeople = 2,
                StartsAt = new DateTimeOffset(2026, 11, 18, from, 0, 0, TimeSpan.FromHours(7)), ExpectedEndAt = new DateTimeOffset(2026, 11, 18, to, 0, 0, TimeSpan.FromHours(7)),
                ResponsibleAccountId = account.Id, ResponsibleAccount = account, CreatorAccount = account, Status = WorkDayPlanStatus.Locked,
            };
        }

        /// <summary>Lan is a confirmed member of the plan with an assignment of it; <paramref name="startsAt"/> null makes it the first of the day.</summary>
        public WorkAssignment AddMember(WorkDayPlan plan, DateTimeOffset? startsAt)
        {
            var row = new WorkAssignment { EmployeeId = Lan.Id, Date = Today, RaftId = Raft.Id, ZoneId = Zone.Id, JobTypeId = Job.Id, WorkDayPlanId = plan.Id, StartsAt = startsAt };
            Store.Add(row);
            row.WorkDayPlan = plan;
            plan.Members.Add(new WorkDayPlanMember { Plan = plan, PlanId = plan.Id, Employee = Lan, EmployeeId = Lan.Id, State = WorkDayMemberState.Accepted, WorkAssignmentId = row.Id });
            return row;
        }

        public IUnitOfWork Uow() => StubProxy.Create<IUnitOfWork>(h =>
        {
            h["SaveChangesAsync"] = _ => ++Saves;
            h["MarkChanged"] = _ => null;
            h["DiscardChanges"] = _ => null;
        });
    }

    private static WorkDayPlanAttendanceService Build(World w) => Build(w, out _);

    private static WorkDayPlanAttendanceService Build(World w, out AttendanceRecordingService recording)
    {
        var plans = new[] { w.Morning, w.Afternoon };
        var plansStub = StubProxy.Create<IWorkDayPlanRepository>(h => h["GetForEditAsync"] = a => plans.FirstOrDefault(p => p.Id == (Guid)a[0]!));
        var user = new FakeCurrentUser(Guid.NewGuid());
        var uow = w.Uow();
        var catalog = new Catalog();
        var audit = new AuditLogService(w.Audit, user, catalog, w.Clock);
        var payPeriods = new PayPeriodLock(StubProxy.Create<IPayrollRepository>(h => h["ListEndingOnOrAfterAsync"] = _ => (IReadOnlyList<Payroll>)new List<Payroll>()), catalog, uow);
        var gates = new WorkDayPlanGates(Options.Create(new WorkPlanOptions()), plansStub, audit, uow, w.Clock);
        recording = new AttendanceRecordingService(
            w.Store, w.Store, StubProxy.Create<IWorkEmployeeReader>(h => h["GetForWorkAsync"] = _ => (IReadOnlyList<Employee>)new List<Employee> { w.Lan }),
            StubProxy.Create<IEmployeeRequestRepository>(_ => { }), plansStub, gates, null!, payPeriods, null!, catalog, user, audit, uow, w.Clock);
        var codes = StubProxy.Create<IPlanAttendanceCodes>(h => h["Read"] = a => w.Codes.GetValueOrDefault((string)a[0]!));
        var employees = StubProxy.Create<IEmployeeRepository>(h => h["GetByAccountIdAsync"] = a => (Guid)a[0]! == w.Lan.AccountId ? w.Lan : null);
        var currentEmployee = StubProxy.Create<ICurrentEmployee>(h => h["get_EmployeeId"] = _ => (Guid?)w.Lan.Id);
        return new WorkDayPlanAttendanceService(plansStub, w.Store, null!, null!, recording, codes, employees, currentEmployee, user, w.Clock);
    }

    private static Task<Result<PlanAttendanceScanned>> Scan(WorkDayPlanAttendanceService service, World w, WorkDayPlan plan, bool checkIn)
    {
        var code = $"{plan.Code}-{(checkIn ? "in" : "out")}";
        w.Codes[code] = new PlanAttendanceCodeContent(plan.Id, checkIn);
        return service.ScanAsync(new ScanPlanAttendance(code), default);
    }

    private static string? Reason(AppError? error) => error?.Details is { } details && details.TryGetValue("reasonCode", out var code) ? code as string : null;

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    public async Task The_code_of_a_plan_not_locked_yet_is_refused_whatever_its_people(WorkDayPlanStatus status)
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.Morning.Status = status;

        var result = await Scan(Build(w), w, w.Morning, checkIn: true);

        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(result.Error));
        Assert.Empty(w.Store.Attendance);
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    public async Task No_check_in_starts_a_plan_that_is_not_locked_whoever_records_it_and_the_refusal_names_the_plan(WorkDayPlanStatus status)
    {
        var w = new World();
        var row = w.AddMember(w.Morning, null);
        w.Morning.Status = status;
        Build(w, out var recording);

        var result = await recording.RecordOnPlanAsync(row, true, AttendanceMethod.Manual, default);

        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(result.Error));
        Assert.Equal((w.Morning.Id, "KNL000001"), (result.Error!.Details!["planId"], result.Error.Details["planCode"]));
        Assert.Contains("Kế hoạch KNL000001 chưa chốt lịch. Hãy chốt lịch trước.", result.Error.Message.Text);
        Assert.Equal(status, w.Morning.Status);
        Assert.Empty(w.Store.Attendance);
        Assert.Equal(0, w.Saves);
    }

    [Fact]
    public async Task A_check_in_that_names_no_plan_is_for_the_plan_of_the_assignment_that_covers_its_time_not_the_latest_one()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.AddMember(w.Afternoon, w.Afternoon.StartsAt);
        Build(w, out var recording);

        Assert.Equal([w.Morning.Id], await recording.PlanCoveringAsync(w.Lan.Id, Today, Start, default));
        Assert.Equal([w.Morning.Id], await recording.PlanCoveringAsync(w.Lan.Id, Today, Start.AddHours(-2), default));
        Assert.Equal([w.Afternoon.Id], await recording.PlanCoveringAsync(w.Lan.Id, Today, w.Afternoon.StartsAt!.Value.AddMinutes(5), default));
        Assert.Empty(await recording.PlanCoveringAsync(Guid.NewGuid(), Today, Start, default));
    }

    [Fact]
    public async Task A_locked_plan_short_of_people_takes_the_check_in_with_a_warning_and_starts_the_plan()
    {
        var w = new World();
        w.AddMember(w.Morning, null);

        var result = await Scan(Build(w), w, w.Morning, checkIn: true);

        Assert.True(result.IsSuccess);
        Assert.Equal("Thiếu 1 người", result.Value!.Warning);
        Assert.Equal(WorkDayPlanStatus.InProgress, w.Morning.Status);
        Assert.Equal(w.Morning.Id, Assert.Single(w.Store.Attendance).SessionPlanId);
    }

    [Fact]
    public async Task A_person_who_has_not_checked_out_of_one_plan_cannot_check_in_on_another_and_a_check_out_must_be_of_the_plan_checked_into()
    {
        var w = new World();
        w.AddMember(w.Morning, null);
        w.AddMember(w.Afternoon, w.Afternoon.StartsAt);
        var service = Build(w);
        await Scan(service, w, w.Morning, checkIn: true);
        w.Clock.Advance(TimeSpan.FromHours(8));

        var second = await Scan(service, w, w.Afternoon, checkIn: true);
        var wrongOut = await Scan(service, w, w.Afternoon, checkIn: false);

        Assert.Equal(("STILL_CHECKED_IN", ErrorKind.Conflict), (Reason(second.Error), second.Error!.Kind));
        Assert.Contains("Bạn chưa chấm công ra KNL000001", second.Error.Message.Text);
        Assert.Contains("Quét mã ra trước hoặc báo người phụ trách", second.Error.Message.Text);
        Assert.Equal("WRONG_PLAN", Reason(wrongOut.Error));
        Assert.Null(w.Store.Attendance.Single().CheckOutAt);
    }

    [Fact]
    public async Task After_checking_out_a_person_checks_in_on_the_next_plan_as_a_new_session_and_the_time_between_is_not_paid()
    {
        var w = new World();
        var first = w.AddMember(w.Morning, null);
        var second = w.AddMember(w.Afternoon, w.Afternoon.StartsAt);
        var service = Build(w);
        await Scan(service, w, w.Morning, checkIn: true);
        w.Clock.Advance(TimeSpan.FromHours(4));
        var checkedOut = await Scan(service, w, w.Morning, checkIn: false);
        var morningOut = w.Clock.GetUtcNow();
        w.Clock.Advance(TimeSpan.FromHours(4));

        var result = await Scan(service, w, w.Afternoon, checkIn: true);

        Assert.True(checkedOut.IsSuccess);
        Assert.True(result.IsSuccess);
        var record = Assert.Single(w.Store.Attendance);
        Assert.Null(record.CheckOutAt);
        Assert.Equal(Start, record.CheckInAt);
        Assert.Equal(w.Afternoon.Id, record.SessionPlanId);
        Assert.Equal(morningOut, first.EndsAt);
        Assert.Equal(w.Clock.GetUtcNow(), second.StartsAt);
        Assert.Equal(w.Clock.GetUtcNow(), result.Value!.At);
        Assert.Equal(WorkDayPlanStatus.InProgress, w.Afternoon.Status);
        Assert.Contains(w.Audit.Added, e => e.Action == "Attendance.Reopened");

        // Scanning the check-in of the plan they are on again records nothing more: it is the time already recorded, not the refusal for another plan.
        var again = await Scan(service, w, w.Afternoon, checkIn: true);
        Assert.Equal(ErrorKind.Conflict, again.Error!.Kind);
        Assert.Null(Reason(again.Error));
    }
}
