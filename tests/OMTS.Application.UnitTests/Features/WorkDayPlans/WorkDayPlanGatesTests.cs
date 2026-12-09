using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.Features.Workforce;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>The check-in gate and the recording gate of the work-day plans: the rules, the setting that turns them off, and the completion of a plan by a record.</summary>
public sealed class WorkDayPlanGatesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.FromHours(7));

    private static readonly FarmingZone Zone = new() { Code = "KV01", Name = "Khu 1" };
    private static readonly Raft Raft = new() { Code = "B01", ZoneId = Zone.Id, Zone = Zone };
    private static readonly Raft OtherRaft = new() { Code = "B02", ZoneId = Zone.Id, Zone = Zone };

    private static WorkDayPlan Plan(WorkDayPlanKind kind, WorkDayPlanStatus status, Raft? raft = null, int required = 2) => new()
    {
        Code = "KNL000001", Kind = kind, Status = status, RequiredPeople = required, ZoneId = Zone.Id, Zone = Zone, RaftId = kind == WorkDayPlanKind.Nursery ? null : (raft ?? Raft).Id,
    };

    /// <summary>The job of an assignment is a field job by its plan kind, whatever its name; null is a job of no kind.</summary>
    private static WorkAssignment Assignment(WorkDayPlanKind? kind, WorkDayPlan? plan) => new()
    {
        Employee = new Employee { FullName = "Lan" }, Zone = Zone, ZoneId = Zone.Id, Raft = Raft, RaftId = Raft.Id,
        JobType = new JobType { Name = kind is null ? "Vệ sinh" : "Việc đã đổi tên", PlanKind = kind }, WorkDayPlanId = plan?.Id,
    };

    private static string? Reason(AppError? error) => error?.Details?["reasonCode"] as string;

    private sealed class Harness
    {
        public WorkDayPlan? Stored { get; set; }
        public int Reads { get; private set; }
        public int Marked { get; private set; }
        public FakeAuditEventRepository Audit { get; } = new();

        public WorkDayPlanGates Gates(bool require, DateTimeOffset? now = null)
        {
            var plans = StubProxy.Create<IWorkDayPlanRepository>(h => h["GetForEditAsync"] = a =>
            {
                Reads++;
                return Stored is { } plan && plan.Id == (Guid)a[0]! ? plan : null;
            });
            var uow = StubProxy.Create<IUnitOfWork>(h => h["MarkChanged"] = _ => { Marked++; return null; });
            var user = new FakeCurrentUser(Guid.NewGuid());
            var clock = new FixedTimeProvider(now ?? Now);
            return new WorkDayPlanGates(Options.Create(new WorkPlanOptions { RequirePlan = require }), plans, new AuditLogService(Audit, user, new FakeStatusCatalog(), clock), uow, clock);
        }
    }

    // ---- Check-in ----

    [Fact]
    public void A_field_job_without_a_plan_is_refused_at_check_in()
    {
        foreach (var kind in new[] { WorkDayPlanKind.Harvest, WorkDayPlanKind.Nursery, WorkDayPlanKind.Seeding })
        {
            var refused = WorkDayPlanGateRules.CheckIn(Assignment(kind, null), null);

            Assert.Equal(ErrorKind.Conflict, refused!.Kind);
            Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(refused));
        }
    }

    [Fact]
    public void A_cancelled_plan_refuses_the_check_in()
    {
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Cancelled);

        Assert.Equal(WorkDayPlanGateRules.PlanClosed, Reason(WorkDayPlanGateRules.CheckIn(Assignment(WorkDayPlanKind.Seeding, plan), plan)));
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    [InlineData(WorkDayPlanStatus.Locked)]
    [InlineData(WorkDayPlanStatus.InProgress)]
    [InlineData(WorkDayPlanStatus.Completed)]
    public void A_plan_short_of_people_or_not_still_lets_them_check_in(WorkDayPlanStatus status)
    {
        var plan = Plan(WorkDayPlanKind.Seeding, status);

        Assert.Null(WorkDayPlanGateRules.CheckIn(Assignment(WorkDayPlanKind.Seeding, plan), plan));
    }

    [Fact]
    public void Other_job_types_are_never_refused_at_check_in()
    {
        Assert.Null(WorkDayPlanGateRules.CheckIn(Assignment(null, null), null));
    }

    [Fact]
    public async Task The_check_in_gate_asks_the_plan_of_each_assignment_once_and_refuses_the_whole_crew()
    {
        var h = new Harness { Stored = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Cancelled) };
        var crew = new[] { Assignment(WorkDayPlanKind.Seeding, h.Stored), Assignment(WorkDayPlanKind.Seeding, h.Stored) };

        var refused = await h.Gates(require: true).CheckInAsync(crew, default);

        Assert.Equal(WorkDayPlanGateRules.PlanClosed, Reason(refused));
        Assert.Equal(1, h.Reads);
    }

    [Fact]
    public async Task With_the_requirement_off_the_check_in_gate_asks_nothing()
    {
        var h = new Harness();

        Assert.Null(await h.Gates(require: false).CheckInAsync([Assignment(WorkDayPlanKind.Harvest, null)], default));
        Assert.Equal(0, h.Reads);
    }

    // ---- Recording ----

    [Fact]
    public void A_plan_of_the_same_kind_and_place_with_its_people_may_be_recorded()
    {
        Assert.Null(WorkDayPlanGateRules.ForRecord(Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Ready), WorkDayPlanKind.Seeding, Zone.Id, Raft.Id));
        Assert.Null(WorkDayPlanGateRules.ForRecord(Plan(WorkDayPlanKind.Harvest, WorkDayPlanStatus.InProgress), WorkDayPlanKind.Harvest, Zone.Id, Raft.Id));
        Assert.Null(WorkDayPlanGateRules.ForRecord(Plan(WorkDayPlanKind.Nursery, WorkDayPlanStatus.Ready), WorkDayPlanKind.Nursery, Zone.Id, null));
    }

    [Fact]
    public void A_plan_of_another_kind_or_place_is_a_mismatch()
    {
        var seeding = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Ready);

        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.ForRecord(seeding, WorkDayPlanKind.Nursery, Zone.Id, null)));
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.ForRecord(seeding, WorkDayPlanKind.Seeding, Zone.Id, OtherRaft.Id)));
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.ForRecord(seeding, WorkDayPlanKind.Seeding, Guid.NewGuid(), Raft.Id)));
    }

    [Fact]
    public void A_care_day_of_a_running_batch_does_not_make_a_batch()
    {
        var careDay = Plan(WorkDayPlanKind.Nursery, WorkDayPlanStatus.Ready);
        careDay.NurseryBatchId = Guid.NewGuid();

        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.ForRecord(careDay, WorkDayPlanKind.Nursery, Zone.Id, null)));
    }

    [Fact]
    public void A_plan_short_of_people_may_be_recorded_but_one_that_is_over_cannot()
    {
        foreach (var open in new[] { WorkDayPlanStatus.Staffing, WorkDayPlanStatus.Locked })
        {
            Assert.Null(WorkDayPlanGateRules.ForRecord(Plan(WorkDayPlanKind.Seeding, open), WorkDayPlanKind.Seeding, Zone.Id, Raft.Id));
        }

        foreach (var status in new[] { WorkDayPlanStatus.Completed, WorkDayPlanStatus.Cancelled })
        {
            Assert.Equal(WorkDayPlanGateRules.PlanClosed, Reason(WorkDayPlanGateRules.ForRecord(Plan(WorkDayPlanKind.Seeding, status), WorkDayPlanKind.Seeding, Zone.Id, Raft.Id)));
        }
    }

    private static readonly DateOnly Today = new(2026, 11, 29);

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    public void A_plan_not_locked_yet_cannot_be_recorded_on_its_day(WorkDayPlanStatus status)
    {
        var plan = Plan(WorkDayPlanKind.Seeding, status);
        plan.WorkDate = Today;

        var refused = WorkDayPlanGateRules.ForRecord(plan, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, today: Today);

        Assert.Equal(ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(refused));
        Assert.Equal(plan.Id, refused.Details!["planId"]);
        Assert.Equal(plan.Code, refused.Details["planCode"]);
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    public void A_plan_of_a_later_day_is_answered_by_the_date_check_not_by_the_lock(WorkDayPlanStatus status)
    {
        var plan = Plan(WorkDayPlanKind.Seeding, status);
        plan.WorkDate = Today.AddDays(1);

        Assert.Null(WorkDayPlanGateRules.ForRecord(plan, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, today: Today));
        Assert.Equal(WorkDayPlanGateRules.PlanNotRunning, Reason(WorkDayPlanGateRules.LockedDate(plan, null, Today).Error));
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Locked)]
    [InlineData(WorkDayPlanStatus.InProgress)]
    public void A_locked_or_running_plan_is_recorded_on_its_day(WorkDayPlanStatus status)
    {
        var plan = Plan(WorkDayPlanKind.Harvest, status);
        plan.WorkDate = Today;

        Assert.Null(WorkDayPlanGateRules.ForRecord(plan, WorkDayPlanKind.Harvest, Zone.Id, Raft.Id, today: Today));
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Staffing)]
    [InlineData(WorkDayPlanStatus.Ready)]
    public void A_plan_of_a_past_day_keeps_the_old_behaviour_whatever_its_status(WorkDayPlanStatus status)
    {
        var plan = Plan(WorkDayPlanKind.Nursery, status);
        plan.WorkDate = Today.AddDays(-1);

        Assert.Null(WorkDayPlanGateRules.ForRecord(plan, WorkDayPlanKind.Nursery, Zone.Id, null, today: Today));
    }

    [Fact]
    public async Task The_recording_gate_reads_today_from_the_cooperative_clock()
    {
        // 28/11 18:00 UTC is 29/11 01:00 in the cooperative (UTC+7): a plan dated 29/11 is today's.
        var utcEvening = new DateTimeOffset(2026, 11, 28, 18, 0, 0, TimeSpan.Zero);
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Ready);
        plan.WorkDate = Today;
        var h = new Harness { Stored = plan };

        var refused = await h.Gates(require: true, utcEvening).ForRecordAsync(plan.Id, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, default);
        plan.Status = WorkDayPlanStatus.Locked;
        var allowed = await h.Gates(require: true, utcEvening).ForRecordAsync(plan.Id, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, default);

        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(refused.Error));
        Assert.Null(allowed.Error);
    }

    [Fact]
    public void A_harvest_lot_from_a_line_whose_plan_is_not_locked_is_refused_on_the_day()
    {
        var plan = Plan(WorkDayPlanKind.Harvest, WorkDayPlanStatus.Ready);
        plan.WorkDate = Today;
        var line = new HarvestPlanLine { Raft = Raft, RaftId = Raft.Id, WorkDayPlan = plan };
        var gates = new Harness().Gates(require: true);

        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(gates.ForHarvestLine(line, null).Error));
        plan.Status = WorkDayPlanStatus.Locked;
        Assert.Null(gates.ForHarvestLine(line, null).Error);
    }

    [Theory]
    [InlineData(WorkDayPlanStatus.Ready)]
    [InlineData(WorkDayPlanStatus.Locked)]
    public void A_harvest_lot_from_a_line_whose_plan_is_of_a_later_day_is_refused_for_its_date(WorkDayPlanStatus status)
    {
        var plan = Plan(WorkDayPlanKind.Harvest, status);
        plan.WorkDate = Today.AddDays(1);
        var line = new HarvestPlanLine { Raft = Raft, RaftId = Raft.Id, WorkDayPlan = plan };

        var refused = new Harness().Gates(require: true).ForHarvestLine(line, null).Error;

        Assert.Equal(WorkDayPlanGateRules.PlanNotRunning, Reason(refused));
    }

    [Fact]
    public async Task A_nursery_completion_from_a_plan_not_locked_is_refused_on_the_day()
    {
        var plan = Plan(WorkDayPlanKind.Nursery, WorkDayPlanStatus.Ready);
        plan.WorkDate = Today;
        plan.NurseryAction = NurseryPlanAction.Complete;
        var batch = new OMTS.Domain.Entities.Cultivation.NurseryBatch { Code = "NU000001", ZoneId = Zone.Id };
        plan.NurseryBatchId = batch.Id;
        var h = new Harness { Stored = plan };

        var refused = await h.Gates(require: true).ForNurseryCompletionAsync(plan.Id, batch, default);
        plan.Status = WorkDayPlanStatus.Locked;
        var allowed = await h.Gates(require: true).ForNurseryCompletionAsync(plan.Id, batch, default);

        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, Reason(refused.Error));
        Assert.Same(plan, allowed.Plan);
    }

    [Fact]
    public async Task A_nursery_completion_without_a_plan_needs_one_unless_the_requirement_is_off()
    {
        var batch = new OMTS.Domain.Entities.Cultivation.NurseryBatch { Code = "NU000001", ZoneId = Zone.Id };
        var h = new Harness();

        var required = await h.Gates(require: true).ForNurseryCompletionAsync(null, batch, default);
        var off = await h.Gates(require: false).ForNurseryCompletionAsync(null, batch, default);

        Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(required.Error));
        Assert.Null(required.Plan);
        Assert.Null(off.Error);
        Assert.Null(off.Plan);
    }

    [Fact]
    public async Task A_record_without_a_plan_needs_one_unless_the_requirement_is_off()
    {
        var h = new Harness();

        var required = await h.Gates(require: true).ForRecordAsync(null, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, default);
        var off = await h.Gates(require: false).ForRecordAsync(null, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, default);

        Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(required.Error));
        Assert.Null(required.Recording);
        Assert.Equal((null, null), (off.Recording, off.Error));
    }

    [Fact]
    public async Task A_plan_that_does_not_exist_is_an_invalid_field()
    {
        var result = await new Harness().Gates(require: true).ForRecordAsync(Guid.NewGuid(), WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, default);

        Assert.Equal((ErrorKind.Validation, WorkDayPlanGates.PlanField), (result.Error!.Kind, result.Error.Details!["field"]));
    }

    [Fact]
    public async Task The_crew_of_a_record_is_the_confirmed_people_of_the_plan_that_have_an_assignment()
    {
        var lan = new Employee { FullName = "Lan" };
        var minh = new Employee { FullName = "Minh" };
        var nam = new Employee { FullName = "Nam" };
        var invited = new Employee { FullName = "Hà" };
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Ready);
        plan.Members =
        [
            new WorkDayPlanMember { Employee = minh, EmployeeId = minh.Id, State = WorkDayMemberState.Accepted, WorkAssignmentId = Guid.NewGuid() },
            new WorkDayPlanMember { Employee = lan, EmployeeId = lan.Id, State = WorkDayMemberState.ConfirmedOnBehalf, WorkAssignmentId = Guid.NewGuid() },
            new WorkDayPlanMember { Employee = nam, EmployeeId = nam.Id, State = WorkDayMemberState.ConfirmedOnBehalf, WorkAssignmentId = null },
            new WorkDayPlanMember { Employee = invited, EmployeeId = invited.Id, State = WorkDayMemberState.Invited },
        ];
        var h = new Harness { Stored = plan };

        var result = await h.Gates(require: true).ForRecordAsync(plan.Id, WorkDayPlanKind.Seeding, Zone.Id, Raft.Id, default);

        Assert.Null(result.Error);
        Assert.Equal(["Lan", "Minh"], result.Recording!.Crew.Select(e => e.FullName));
    }

    [Fact]
    public void A_harvest_lot_takes_the_plan_of_its_line_and_refuses_another_plan()
    {
        var plan = Plan(WorkDayPlanKind.Harvest, WorkDayPlanStatus.Ready);
        var line = new HarvestPlanLine { Raft = Raft, RaftId = Raft.Id, WorkDayPlan = plan };
        var gates = new Harness().Gates(require: true);

        var named = gates.ForHarvestLine(line, plan.Id);
        var left = gates.ForHarvestLine(line, null);
        var other = gates.ForHarvestLine(line, Guid.NewGuid());

        Assert.Same(plan, named.Recording!.Plan);
        Assert.Same(plan, left.Recording!.Plan);
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(other.Error));
    }

    [Fact]
    public void A_harvest_line_without_a_plan_needs_one_unless_the_requirement_is_off()
    {
        var line = new HarvestPlanLine { Raft = Raft, RaftId = Raft.Id };
        var h = new Harness();

        Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(h.Gates(require: true).ForHarvestLine(line, null).Error));
        Assert.Equal((null, null), h.Gates(require: false).ForHarvestLine(line, null));
    }

    [Fact]
    public void With_the_requirement_off_a_lot_that_names_no_plan_goes_the_old_way_even_when_its_line_has_one()
    {
        var plan = Plan(WorkDayPlanKind.Harvest, WorkDayPlanStatus.Staffing);
        var line = new HarvestPlanLine { Raft = Raft, RaftId = Raft.Id, WorkDayPlan = plan };
        var gates = new Harness().Gates(require: false);

        Assert.Equal((null, null), gates.ForHarvestLine(line, null));
        Assert.Same(plan, gates.ForHarvestLine(line, plan.Id).Recording!.Plan);
    }

    [Fact]
    public void A_harvest_lot_without_a_line_is_refused_with_plan_required_while_plans_are_required()
    {
        var older = AppError.Conflict(UserMessages.HarvestNeedsPlan);
        var h = new Harness();

        var refused = h.Gates(require: true).HarvestWithoutLine(older);

        Assert.Equal(ErrorKind.Conflict, refused.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(refused));
        Assert.Same(older, h.Gates(require: false).HarvestWithoutLine(older));
    }

    [Theory]
    [InlineData(WorkDayPlanKind.Harvest)]
    [InlineData(WorkDayPlanKind.Nursery)]
    [InlineData(WorkDayPlanKind.Seeding)]
    public void A_field_assignment_outside_a_plan_is_refused_with_plan_required(WorkDayPlanKind kind)
    {
        var job = new JobType { Name = "Tên khác", PlanKind = kind };
        var refused = WorkDayPlanGateRules.AssignmentNeedsPlan(job.Name);

        Assert.Equal(ErrorKind.Conflict, refused.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanRequired, Reason(refused));
        Assert.True(WorkDayPlanGateRules.IsFieldJob(job));
        Assert.False(WorkDayPlanGateRules.IsFieldJob(new JobType { Name = "Thu hoạch" }));
        Assert.False(WorkDayPlanGateRules.IsFieldJob(null));
    }

    [Fact]
    public void A_harvest_line_whose_plan_is_short_still_takes_the_lot()
    {
        var line = new HarvestPlanLine { Raft = Raft, RaftId = Raft.Id, WorkDayPlan = Plan(WorkDayPlanKind.Harvest, WorkDayPlanStatus.Staffing) };

        var (recording, error) = new Harness().Gates(require: true).ForHarvestLine(line, null);

        Assert.Null(error);
        Assert.NotNull(recording);
    }

    // ---- Completion ----

    [Fact]
    public void A_record_completes_the_plan_it_was_saved_from_and_audits_it()
    {
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.InProgress);
        var h = new Harness();

        h.Gates(require: true).Complete(plan, "Phiên thả giống đã được ghi nhận từ kế hoạch.");

        Assert.Equal((WorkDayPlanStatus.Completed, Now), (plan.Status, plan.CompletedAt));
        Assert.Equal(1, h.Marked);
        Assert.Contains(h.Audit.Added, e => e.Action == "WorkDayPlan.StatusChanged" && e.RecordCode == "KNL000001");
    }

    [Fact]
    public void A_plan_that_is_over_is_not_completed_again()
    {
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Cancelled);
        var h = new Harness();

        h.Gates(require: false).Complete(plan, "x");

        Assert.Equal(WorkDayPlanStatus.Cancelled, plan.Status);
        Assert.Equal(0, h.Marked);
    }

    [Fact]
    public void The_setting_defaults_to_requiring_a_plan()
    {
        Assert.True(new WorkPlanOptions().RequirePlan);
        Assert.Equal("WorkPlans", WorkPlanOptions.SectionName);
    }

    // ---- Reading by the Accountant ----

    private static AccountAccess Staff(FixedRole role) => new(
        Guid.NewGuid(), SubjectType.Staff, false, [new ZoneGrant(null, Guid.NewGuid(), role.Code, role.Name, role.GrantedPermissions)]);

    [Fact]
    public void The_accountant_reads_plans_but_neither_staffs_edits_nor_cancels_them()
    {
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Ready);
        var accountant = Staff(FixedRoles.Accountant);

        Assert.True(WorkDayPlanAccess.MayRead(accountant));
        Assert.True(WorkDayPlanAccess.MayReadDay(accountant));
        Assert.True(WorkDayPlanAccess.MaySee(accountant, plan));
        Assert.False(WorkDayPlanAccess.MayStaff(accountant, plan));
        Assert.False(WorkDayPlanAccess.MayEdit(accountant, plan));
        Assert.False(WorkDayPlanAccess.MayCancel(accountant, plan));
        Assert.True(WorkDayPlanAccess.MayPayOutsiders(accountant));
    }

    [Fact]
    public void The_zone_manager_keeps_its_rights_and_a_field_employee_reads_nothing()
    {
        var plan = Plan(WorkDayPlanKind.Seeding, WorkDayPlanStatus.Ready);
        var manager = new AccountAccess(
            Guid.NewGuid(), SubjectType.Staff, false, [new ZoneGrant(Zone.Id, Guid.NewGuid(), FixedRoles.ZoneManager.Code, FixedRoles.ZoneManager.Name, FixedRoles.ZoneManager.GrantedPermissions)]);
        var employee = Staff(FixedRoles.Employee);

        Assert.True(WorkDayPlanAccess.MayRead(manager) && WorkDayPlanAccess.MayStaff(manager, plan));
        Assert.False(WorkDayPlanAccess.ReadsAsAccountant(manager));
        Assert.False(WorkDayPlanAccess.MayRead(employee));
        Assert.False(WorkDayPlanAccess.MayReadDay(employee));
    }
}
