using Microsoft.Extensions.Options;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Cultivation.Nursery;
using OMTS.Application.Features.Files;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.Features.Workforce;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Application.UnitTests.Features.Authorization;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Application.UnitTests.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Cultivation;

/// <summary>
/// "Hoàn tất ươm" is its own work-day plan (the trip to fetch the nursery seed): the people to be checked out are the confirmed members of that plan on its work date, not the crew of the plan that started
/// the batch. Without a plan (gates off) there is no crew to ask.
/// </summary>
public sealed class NurseryCompletionCrewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly DateOnly Started = new(2026, 11, 20);

    private sealed class World
    {
        public FarmingZone Zone { get; } = new() { Code = "KV01", StatusId = StatusIds.Usage.InUse };
        public Employee StartHand { get; } = new() { Code = "NV001", FullName = "An", StatusId = StatusIds.Employee.Working };
        public Employee FetchHand { get; } = new() { Code = "NV002", FullName = "Bình", StatusId = StatusIds.Employee.Working };
        public JobType Job { get; } = new() { Name = "Ươm giống", StatusId = StatusIds.Usage.InUse, PlanKind = WorkDayPlanKind.Nursery };
        public AssignmentStore Store { get; }
        public NurseryBatch Batch { get; }
        public WorkDayPlan Plan { get; }

        public World()
        {
            Store = new([StartHand, FetchHand], [], Job);
            Batch = new NurseryBatch { Code = "NU000001", ZoneId = Zone.Id, Zone = Zone, StatusId = StatusIds.NurseryBatch.Nursing, QuantityIn = 100, StartDate = Started };
            Batch.Crew.Add(new NurseryRecordEmployee { NurseryBatch = Batch, NurseryBatchId = Batch.Id, Employee = StartHand, EmployeeId = StartHand.Id });
            Store.Add(new WorkAssignment { EmployeeId = StartHand.Id, Date = Started, ZoneId = Zone.Id, JobTypeId = Job.Id });

            var account = new Account { DisplayName = "Quản lý vùng" };
            Plan = new WorkDayPlan
            {
                Code = "KNL000009", Kind = WorkDayPlanKind.Nursery, NurseryAction = NurseryPlanAction.Complete, NurseryBatchId = Batch.Id, WorkDate = Today, ZoneId = Zone.Id, Zone = Zone,
                RequiredPeople = 1, ResponsibleAccountId = account.Id, ResponsibleAccount = account, CreatorAccount = account, Status = WorkDayPlanStatus.Locked,
            };
            var assignment = new WorkAssignment { EmployeeId = FetchHand.Id, Date = Today, ZoneId = Zone.Id, JobTypeId = Job.Id, WorkDayPlanId = Plan.Id };
            Store.Add(assignment);
            Plan.Members.Add(new WorkDayPlanMember { Plan = Plan, PlanId = Plan.Id, Employee = FetchHand, EmployeeId = FetchHand.Id, State = WorkDayMemberState.Accepted, WorkAssignmentId = assignment.Id });
        }

        /// <summary>The service with only what a refusal before the photos needs: the pictures, notices and views are never reached.</summary>
        private NurseryCompletionService Service(bool requirePlan = true)
        {
            var user = new FakeCurrentUser(Guid.NewGuid());
            var clock = new FixedTimeProvider(Now);
            var uow = StubProxy.Create<IUnitOfWork>(h => { h["MarkChanged"] = _ => null; h["ExpectRowVersion"] = _ => null; });
            var audit = new AuditLogService(new FakeAuditEventRepository(), user, new FakeStatusCatalog(), clock);
            var batches = StubProxy.Create<INurseryBatchRepository>(h => h["GetForEditAsync"] = _ => Batch);
            var plans = StubProxy.Create<IWorkDayPlanRepository>(h => h["GetForEditAsync"] = a => (Guid)a[0]! == Plan.Id ? Plan : null);
            var zoneAccess = ZoneAccessKit.Guard(ZoneAccessKit.Owner());
            var crew = new RecordCrewAttendance(
                Store, Store, StubProxy.Create<IAttendanceSettingsRepository>(h => h["ListAsync"] = _ => (IReadOnlyList<AttendanceSettingsVersion>)new List<AttendanceSettingsVersion>()),
                StubProxy.Create<IWorkEmployeeReader>(h => h["GetForWorkAsync"] = _ => (IReadOnlyList<Employee>)new List<Employee> { StartHand, FetchHand }), zoneAccess, audit,
                new PayPeriodLock(StubProxy.Create<IPayrollRepository>(h => h["ListEndingOnOrAfterAsync"] = _ => (IReadOnlyList<Payroll>)new List<Payroll>()), new FakeStatusCatalog(), uow), uow, user, clock);
            return new NurseryCompletionService(
                batches, null!, null!, null!, crew, new WorkDayPlanGates(Options.Create(new WorkPlanOptions { RequirePlan = requirePlan }), plans, audit, uow, clock), null!, zoneAccess,
                new RowVersionGuard(StubProxy.Create<IAccountRepository>(_ => { }), uow), audit, uow, user, clock);
        }

        public Task<Result<NurseryBatchSaved>> CompleteAsync(Guid? planId, bool requirePlan = true, bool ownerApproved = false, string? reason = null) =>
            Service(requirePlan).CompleteAsync(Batch.Id, new CompleteNurseryRequest(50m, null, RowVersionGuard.Encode(Batch.RowVersion), WorkDayPlanId: planId, OwnerApproved: ownerApproved, ApprovalReason: reason), [], default);

        public void CheckOut(Employee employee, DateOnly day) =>
            Store.Add(new Attendance { EmployeeId = employee.Id, Date = day, CheckInAt = Now.AddHours(-3), CheckOutAt = Now.AddHours(-1) });
    }

    private static string? Reason(AppError? error) => error?.Details is { } details && details.TryGetValue("reasonCode", out var code) ? code as string : null;

    /// <summary>The refusal that follows the crew check when no photo is sent: proof that the completion went past it.</summary>
    private static void AssertPassedTheCrewCheck(AppError? error)
    {
        Assert.Equal(ErrorKind.Validation, error!.Kind);
        Assert.Equal(StepPhotoService.Field, error.Details!["field"]);
    }

    [Fact]
    public async Task The_start_crew_not_checked_out_does_not_block_the_completion()
    {
        var w = new World();
        w.CheckOut(w.FetchHand, Today);

        var result = await w.CompleteAsync(w.Plan.Id);

        AssertPassedTheCrewCheck(result.Error);
    }

    [Fact]
    public async Task The_completion_crew_not_checked_out_blocks_the_completion()
    {
        var w = new World();

        var result = await w.CompleteAsync(w.Plan.Id);

        Assert.Equal(RecordCrewAttendance.ReasonCode, Reason(result.Error));
        var names = ((IEnumerable<OpenAttendanceEmployee>)result.Error!.Details!["employees"]!).Select(e => e.Name).ToList();
        Assert.Equal(["Bình"], names);
    }

    [Fact]
    public async Task The_completion_checks_out_whoever_is_still_working()
    {
        var w = new World();
        var record = new Attendance { EmployeeId = w.FetchHand.Id, Date = Today, CheckInAt = Now.AddHours(-2) };
        w.Store.Add(record);

        var result = await w.CompleteAsync(w.Plan.Id);

        AssertPassedTheCrewCheck(result.Error);
        Assert.Equal((Now, AttendanceMethod.Manual), (record.CheckOutAt!.Value, record.CheckOutMethod!.Value));
        Assert.Contains("NU000001", record.CheckOutReason);
    }

    [Fact]
    public async Task A_shift_forgotten_longer_than_the_longest_shift_still_blocks_and_is_left_open()
    {
        var w = new World();
        var record = new Attendance { EmployeeId = w.FetchHand.Id, Date = Today, CheckInAt = Now.AddHours(-30) };
        w.Store.Add(record);

        var result = await w.CompleteAsync(w.Plan.Id);

        Assert.Equal(RecordCrewAttendance.ReasonCode, Reason(result.Error));
        Assert.Null(record.CheckOutAt);
    }

    [Fact]
    public async Task A_completion_with_no_plan_is_refused_while_plans_are_required()
    {
        var w = new World();

        var result = await w.CompleteAsync(null);

        Assert.Equal(ErrorKind.Conflict, result.Error!.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(result.Error));
    }

    [Fact]
    public async Task A_completion_with_no_plan_checks_no_crew_while_the_plan_gates_are_off()
    {
        var w = new World();

        var result = await w.CompleteAsync(null, requirePlan: false);

        AssertPassedTheCrewCheck(result.Error);
    }

    [Fact]
    public async Task The_owner_completes_for_a_crew_still_in_with_a_reason()
    {
        var w = new World();

        var withoutApproval = await w.CompleteAsync(w.Plan.Id);
        var approved = await w.CompleteAsync(w.Plan.Id, ownerApproved: true, reason: "Người làm quên điểm danh ra về");

        Assert.Equal(RecordCrewAttendance.ReasonCode, Reason(withoutApproval.Error));
        AssertPassedTheCrewCheck(approved.Error);
    }
}
