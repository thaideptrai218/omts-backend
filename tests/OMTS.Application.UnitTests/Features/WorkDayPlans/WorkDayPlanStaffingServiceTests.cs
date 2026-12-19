using Microsoft.Extensions.Caching.Memory;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Employees;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.Features.Workforce;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// The people of a work-day plan with the real assignment rules: confirming on behalf gives the assignment of the day, taking a person off removes it (not after a check-in), the status follows the people,
/// and the plan of a harvest line follows the line.
/// </summary>
public sealed partial class WorkDayPlanStaffingServiceTests
{
    // Business day 18/11/2026 at 09:00 (UTC+7).
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 9, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateOnly Today = new(2026, 11, 18);
    private static readonly DateOnly Tomorrow = Today.AddDays(1);

    private sealed class Catalog : IStatusCatalog
    {
        public string CodeOf(int statusId) => $"S{statusId}";

        public string DisplayNameOf(int statusId) => $"Status {statusId}";
    }

    private sealed class Fixture
    {
        public FarmingZone Zone { get; } = new() { Code = "KV01", Name = "Khu 1", StatusId = StatusIds.Usage.InUse };
        public Raft Raft { get; }
        public Raft OtherRaft { get; }
        public Employee Lan { get; } = Worker("NV001", "Lan");
        public Employee Minh { get; } = Worker("NV002", "Minh");
        public Employee Nam { get; } = Worker("NV003", "Nam");
        public JobType Job { get; } = new() { Name = "Việc thả giống", StatusId = StatusIds.Usage.InUse, PlanKind = WorkDayPlanKind.Seeding };
        public AssignmentStore Store { get; }
        public WorkDayPlan Plan { get; }
        public List<WorkDayPlanMember> Removed { get; } = [];
        public List<string> Notices { get; } = [];
        /// <summary>The types of the notices, in the order they were sent.</summary>
        public List<string> NoticeTypes { get; } = [];
        /// <summary>The ZNS messages sent, and the template the cooperative configured (empty = none).</summary>
        public List<ZnsMessage> Zns { get; } = [];
        public WorkInvitationZnsOptions ZnsSettings { get; } = new();
        /// <summary>The accounts of the cooperative Owners, and the other accounts the repository knows.</summary>
        public List<Guid> Owners { get; } = [];
        public List<Account> Accounts { get; } = [];
        public Dictionary<Guid, WorkDayPlanRecordRow> Records { get; } = [];
        public FakeAuditEventRepository Audit { get; } = new();
        public int Saves { get; private set; }
        /// <summary>Saves that fail, in order (a conflict with another writer); the rest succeed.</summary>
        public Queue<Exception?> SaveFailures { get; } = [];
        /// <summary>Transactions that committed and that rolled back, and the resources locked inside them.</summary>
        public int Commits { get; private set; }
        public int Rollbacks { get; private set; }
        public List<string> Locks { get; } = [];
        public List<string> Bodies { get; } = [];
        /// <summary>What the database holds again once the failed attempt is forgotten: the test puts the other writer's change here.</summary>
        public Action? OnDiscard { get; set; }
        public int Discards { get; private set; }

        public Fixture(int required, DateOnly? day = null)
        {
            Raft = new Raft { Code = "B01", ZoneId = Zone.Id, Zone = Zone, StatusId = StatusIds.Usage.InUse };
            OtherRaft = new Raft { Code = "B02", ZoneId = Zone.Id, Zone = Zone, StatusId = StatusIds.Usage.InUse };
            Store = new([Lan, Minh, Nam], [Raft, OtherRaft], Job);
            var account = new Account { DisplayName = "Quản lý vùng" };
            Plan = new WorkDayPlan
            {
                Code = "KNL000001",
                Kind = WorkDayPlanKind.Seeding,
                WorkDate = day ?? Tomorrow,
                ZoneId = Zone.Id,
                Zone = Zone,
                RaftId = Raft.Id,
                Raft = Raft,
                RequiredPeople = required,
                ResponsibleAccountId = account.Id,
                ResponsibleAccount = account,
                CreatorAccount = account,
            };
        }

        private static Employee Worker(string code, string name) => new() { Code = code, FullName = name, StatusId = StatusIds.Employee.Working };

        public WorkDayPlanMember Invited(Employee employee, DateTimeOffset? deadline = null)
        {
            var member = new WorkDayPlanMember { Plan = Plan, PlanId = Plan.Id, Employee = employee, EmployeeId = employee.Id, State = WorkDayMemberState.Invited, InvitedAt = Now, Deadline = deadline ?? Now.AddMinutes(30) };
            Plan.Members.Add(member);
            return member;
        }

        public IUnitOfWork Uow() => new TransactionalUnitOfWork(this);

        /// <summary>What a rollback gives back: the assignments, the members and the plan as they were when the transaction began.</summary>
        private Action Snapshot()
        {
            var rows = Store.Rows.Select(r => (Row: r, r.StartsAt, r.Date, r.RaftId, r.WorkDayPlanId)).ToList();
            var members = Plan.Members.Select(m => (Member: m, m.State, m.WorkAssignmentId, m.Deadline, m.RespondedAt, m.Reason)).ToList();
            var status = Plan.Status;
            return () =>
            {
                Store.Rows.Clear();
                foreach (var (row, startsAt, date, raftId, planId) in rows)
                {
                    (row.StartsAt, row.Date, row.RaftId, row.WorkDayPlanId) = (startsAt, date, raftId, planId);
                    Store.Rows.Add(row);
                }

                Plan.Members.Clear();
                foreach (var (member, state, assignmentId, deadline, respondedAt, reason) in members)
                {
                    (member.State, member.WorkAssignmentId, member.Deadline, member.RespondedAt, member.Reason) = (state, assignmentId, deadline, respondedAt, reason);
                    Plan.Members.Add(member);
                }

                Plan.Status = status;
            };
        }

        /// <summary>A unit of work with transactions: a save inside one only counts when it commits, and a failure or a refusal gives the snapshot back.</summary>
        private sealed class TransactionalUnitOfWork(Fixture f) : IUnitOfWork
        {
            private bool _inTransaction;

            public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
                f.SaveFailures.TryDequeue(out var failure) && failure is not null ? throw failure : Task.FromResult(++f.Saves);

            public Task ReloadAsync(object entity, CancellationToken cancellationToken = default) => Task.CompletedTask;

            public void DiscardChanges()
            {
                f.Discards++;
                f.OnDiscard?.Invoke();
            }

            public void ExpectRowVersion(OMTS.Domain.Common.AuditableEntity entity, byte[] rowVersion)
            {
            }

            public void MarkChanged(OMTS.Domain.Common.AuditableEntity entity)
            {
            }

            public async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> work, Func<T, bool>? commitWhen = null, CancellationToken cancellationToken = default)
            {
                if (_inTransaction)
                {
                    return await work();
                }

                _inTransaction = true;
                var restore = f.Snapshot();
                try
                {
                    var result = await work();
                    if (commitWhen is not null && !commitWhen(result))
                    {
                        f.Rollbacks++;
                        restore();
                    }
                    else
                    {
                        f.Commits++;
                    }

                    return result;
                }
                catch
                {
                    f.Rollbacks++;
                    restore();
                    throw;
                }
                finally
                {
                    _inTransaction = false;
                }
            }

            public Task LockAsync(string resource, CancellationToken cancellationToken = default)
            {
                if (_inTransaction)
                {
                    f.Locks.Add(resource);
                }

                return Task.CompletedTask;
            }
        }
    }

    private sealed class FakeZnsOutbox(List<ZnsMessage> queued) : IZnsOutbox
    {
        public void Enqueue(ZnsMessage message) => queued.Add(message);
    }

    private static AccountAccess Owner() => new(Guid.NewGuid(), SubjectType.CooperativeOwner, false, []);

    /// <summary>A staff account with no right on work: the account of an employee profile, answering its own invitations.</summary>
    private static AccountAccess Worker(Employee employee)
    {
        employee.AccountId ??= Guid.NewGuid();
        return new(employee.AccountId.Value, SubjectType.Staff, false, []);
    }

    private static AccountAccess Manager(Guid zoneId) => new(
        Guid.NewGuid(), SubjectType.Staff, false,
        [new ZoneGrant(zoneId, Guid.NewGuid(), FixedRoles.ZoneManager.Code, FixedRoles.ZoneManager.Name, FixedRoles.ZoneManager.GrantedPermissions)]);

    private sealed record Services(WorkDayPlanStaffingService Staffing, WorkDayPlanHarvestLink Link, WorkDayPlanExpiryService Expiry);

    private static Services Build(Fixture f, AccountAccess caller)
    {
        var cache = new PermissionCache(new MemoryCache(new MemoryCacheOptions()));
        cache.Set(cache.KeyFor(caller.AccountId), caller);
        var accountsStub = StubProxy.Create<IAccountRepository>(h =>
        {
            h["GetDisplayNamesAsync"] = _ => (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();
            h["GetByIdAsync"] = a => f.Accounts.FirstOrDefault(x => x.Id == (Guid)a[0]!) ?? f.Plan.ResponsibleAccount;
        });
        var permissions = new PermissionService(accountsStub, StubProxy.Create<IAccessGrantRepository>(_ => { }), StubProxy.Create<IFarmingZoneRepository>(_ => { }), cache);
        var user = new FakeCurrentUser(caller.AccountId);
        var guard = new ZoneAccessGuard(user, permissions);
        var uow = f.Uow();
        var clock = new FixedTimeProvider(Now);
        var catalog = new Catalog();
        var audit = new AuditLogService(f.Audit, user, catalog, clock);
        var payPeriods = new PayPeriodLock(StubProxy.Create<IPayrollRepository>(h => h["ListEndingOnOrAfterAsync"] = _ => (IReadOnlyList<Payroll>)new List<Payroll>()), catalog, uow);
        var employees = new[] { f.Lan, f.Minh, f.Nam };
        var work = new WorkAssignmentService(
            f.Store,
            f.Store,
            StubProxy.Create<IWorkEmployeeReader>(h => h["GetForWorkAsync"] = a => (IReadOnlyList<Employee>)employees.Where(e => ((IReadOnlyCollection<Guid>)a[0]!).Contains(e.Id)).ToList()),
            StubProxy.Create<IEmployeeRepository>(h =>
            {
                h["AddWorkingZone"] = _ => null;
                h["GetForEditAsync"] = a => employees.FirstOrDefault(e => e.Id == (Guid)a[0]!);
            }),
            StubProxy.Create<IEmployeeRequestRepository>(_ => { }),
            StubProxy.Create<IRaftRepository>(h => h["GetByIdsAsync"] = a => (IReadOnlyList<Raft>)new[] { f.Raft, f.OtherRaft }.Where(r => ((IReadOnlyCollection<Guid>)a[0]!).Contains(r.Id)).ToList()),
            StubProxy.Create<IFarmingZoneRepository>(h => h["GetByIdsAsync"] = a => (IReadOnlyList<FarmingZone>)new[] { f.Zone }.Where(z => ((IReadOnlyCollection<Guid>)a[0]!).Contains(z.Id)).ToList()),
            guard, payPeriods, catalog, user, new WorkDayPlanGates(Microsoft.Extensions.Options.Options.Create(new WorkPlanOptions()), StubProxy.Create<IWorkDayPlanRepository>(_ => { }), audit, uow, clock), audit, uow, clock);
        var plansStub = StubProxy.Create<IWorkDayPlanRepository>(h =>
        {
            h["GetForEditAsync"] = a => (Guid)a[0]! == f.Plan.Id ? f.Plan : null;
            h["AddMember"] = a =>
            {
                var member = (WorkDayPlanMember)a[0]!;
                if (!f.Plan.Members.Contains(member))
                {
                    f.Plan.Members.Add(member);
                }

                return null;
            };
            h["RemoveMember"] = a =>
            {
                f.Removed.Add((WorkDayPlanMember)a[0]!);
                return null;
            };
            h["ListPlansOfEmployeeAsync"] = a => (IReadOnlyList<WorkDayPlan>)(f.Plan.WorkDate >= (DateOnly)a[1]! && f.Plan.Members.Any(m => m.EmployeeId == (Guid)a[0]!) ? [f.Plan] : []);
            h["VoucherCodesAsync"] = _ => (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();
            h["RecordsOfAsync"] = _ => (IReadOnlyDictionary<Guid, WorkDayPlanRecordRow>)f.Records;
            h["ListPlanIdsWithOverdueInvitationsAsync"] = _ => (IReadOnlyList<Guid>)new List<Guid> { f.Plan.Id };
            h["ResponsibleCandidatesAsync"] = _ => (IReadOnlyList<Account>)new List<Account>();
        });
        var access = new WorkDayPlanAccess(new WorkPlanAccessService(user, permissions), plansStub, accountsStub, StubProxy.Create<IZoneRecipientQuery>(h => h["GetCooperativeOwnersAsync"] = _ => (IReadOnlyList<Guid>)f.Owners));
        var views = new WorkDayPlanViews(accountsStub, plansStub, access, clock);
        var notifier = new WorkDayPlanNotifier(StubProxy.Create<INotificationDispatcher>(h =>
            h["NotifyAsync"] = a => { var content = (NotificationContent)a[1]!; f.Notices.Add(content.Title); f.NoticeTypes.Add(content.Type); f.Bodies.Add(content.Message.Text); return null; }));
        var zns = new WorkInvitationZns(Microsoft.Extensions.Options.Options.Create(f.ZnsSettings), new FakeZnsOutbox(f.Zns));
        var settler = new WorkDayPlanSettler(notifier, audit, uow, user, clock);
        var staffing = new WorkDayPlanStaffingService(
            plansStub, f.Store, f.Store,
            StubProxy.Create<IEmployeeRepository>(h =>
            {
                h["GetForEditAsync"] = a => employees.FirstOrDefault(e => e.Id == (Guid)a[0]!);
                h["GetByAccountIdAsync"] = a => employees.FirstOrDefault(e => e.AccountId == (Guid)a[0]!);
            }),
            StubProxy.Create<IEmployeeRequestRepository>(_ => { }),
            StubProxy.Create<IJobTypeRepository>(h => h["FindInUseByPlanKindAsync"] = _ => f.Job),
            new EmployeeCallerAccess(user, permissions, clock), work, access, views, settler, notifier, zns, payPeriods,
            new RecordCrewAttendance(
                f.Store, f.Store, StubProxy.Create<IAttendanceSettingsRepository>(h => h["ListAsync"] = _ => (IReadOnlyList<AttendanceSettingsVersion>)new List<AttendanceSettingsVersion>()),
                StubProxy.Create<IWorkEmployeeReader>(h => h["GetForWorkAsync"] = a => (IReadOnlyList<Employee>)employees.Where(e => ((IReadOnlyCollection<Guid>)a[0]!).Contains(e.Id)).ToList()), guard, audit, payPeriods, uow, user, clock),
            new RowVersionGuard(accountsStub, uow), user, audit, uow, clock);
        var crud = new WorkDayPlanCrudService(
            plansStub, null!, null!, null!, null!, null!, null!, accountsStub, access, views, null!, staffing, settler, notifier, null!, null!, null!, new RowVersionGuard(accountsStub, uow), user, audit, uow, clock);
        return new Services(staffing, new WorkDayPlanHarvestLink(plansStub, null!, access, staffing, crud, settler, StubProxy.Create<IJobTypeRepository>(h => h["FindInUseByPlanKindAsync"] = _ => f.Job), user, audit, uow), new WorkDayPlanExpiryService(plansStub, notifier, audit, uow, clock));
    }

    private static ConfirmWorkDayMemberRequest Confirm(bool move = false) => new("Gọi điện xác nhận", move);

    // ---- Confirming ----

    [Fact]
    public async Task Confirming_for_a_person_gives_the_assignment_of_the_day_on_the_place_of_the_plan_and_fills_the_plan()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        f.Minh.AccountId = Guid.NewGuid();
        var late = f.Invited(f.Minh);

        var result = await Build(f, Owner()).Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);

        Assert.True(result.IsSuccess);
        var assignment = Assert.Single(f.Store.Rows);
        Assert.Equal((f.Lan.Id, Tomorrow, f.Raft.Id, f.Zone.Id, f.Job.Id, f.Plan.Id), (assignment.EmployeeId, assignment.Date, assignment.RaftId, assignment.ZoneId, assignment.JobTypeId, assignment.WorkDayPlanId));
        Assert.Equal((WorkDayMemberState.ConfirmedOnBehalf, assignment.Id), (lan.State, lan.WorkAssignmentId));
        Assert.Equal("Gọi điện xác nhận", lan.Reason);
        Assert.Equal(WorkDayPlanStatus.Ready, f.Plan.Status);
        Assert.Equal(WorkDayMemberState.Unsuccessful, late.State);
        Assert.Equal(WorkDayPlanStatus.Ready, result.Value!.Status);
        Assert.Equal(1, f.Saves);
        Assert.Contains(f.Notices, n => n.Contains("Đã đủ người"));
        Assert.Contains(f.Notices, n => n.Contains("Lời mời không thành công"));
    }

    [Fact]
    public async Task A_plan_stays_short_until_the_last_person_is_confirmed()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        var minh = f.Invited(f.Minh);
        var services = Build(f, Owner());

        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        Assert.Equal(WorkDayPlanStatus.Staffing, f.Plan.Status);
        Assert.Equal(WorkDayMemberState.Invited, minh.State);

        var done = await services.Staffing.ConfirmAsync(f.Plan.Id, minh.Id, Confirm(), default);

        Assert.Equal(WorkDayPlanStatus.Ready, done.Value!.Status);
        Assert.Equal(2, f.Store.Rows.Count);
    }

    [Fact]
    public async Task The_detail_names_the_record_made_from_the_plan_and_none_before()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Owner());

        var before = await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        Assert.Null(before.Value!.Record);

        var recordId = Guid.NewGuid();
        var cycleId = Guid.NewGuid();
        f.Records[f.Plan.Id] = new WorkDayPlanRecordRow(f.Plan.Id, "SeedingRecord", recordId, null, cycleId);
        var after = await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);

        Assert.Equal(("SeedingRecord", recordId, cycleId), (after.Value!.Record!.Kind, after.Value.Record.Id, after.Value.Record.CycleId));
    }

    [Fact]
    public async Task Confirming_needs_a_reason()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);

        var result = await Build(f, Owner()).Staffing.ConfirmAsync(f.Plan.Id, lan.Id, new ConfirmWorkDayMemberRequest("  "), default);

        Assert.Equal(ErrorKind.Validation, result.Error!.Kind);
        Assert.Empty(f.Store.Rows);
        Assert.Equal(WorkDayMemberState.Invited, lan.State);
    }

    [Fact]
    public async Task A_person_on_another_raft_that_day_is_asked_about_and_moved_only_when_told_to()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        f.Store.Add(new WorkAssignment { EmployeeId = f.Lan.Id, Date = Tomorrow, RaftId = f.OtherRaft.Id, ZoneId = f.Zone.Id, JobTypeId = f.Job.Id });
        var services = Build(f, Owner());

        var refused = await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);

        Assert.Equal(MessageCodes.Labor06, refused.Error!.Message.Code);
        Assert.Equal(WorkDayMemberState.Invited, lan.State);
        Assert.Equal(f.OtherRaft.Id, f.Store.Rows.Single().RaftId);

        var moved = await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(move: true), default);

        Assert.True(moved.IsSuccess);
        var assignment = Assert.Single(f.Store.Rows);
        Assert.Equal((f.Raft.Id, f.Plan.Id), (assignment.RaftId, assignment.WorkDayPlanId));
    }

    [Fact]
    public async Task A_zone_manager_staffs_a_plan_of_its_zone_and_not_one_of_another_zone()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);

        var denied = await Build(f, Manager(Guid.NewGuid())).Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        Assert.Equal(ErrorKind.NotFound, denied.Error!.Kind);

        var allowed = await Build(f, Manager(f.Zone.Id)).Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        Assert.True(allowed.IsSuccess);
    }

    // ---- Taking people off ----

    [Fact]
    public async Task Taking_a_confirmed_person_off_removes_the_assignment_and_makes_the_plan_short_again()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        Assert.Equal(WorkDayPlanStatus.Ready, f.Plan.Status);

        var result = await services.Staffing.RemoveMemberAsync(f.Plan.Id, lan.Id, null, default);

        Assert.True(result.IsSuccess);
        Assert.Empty(f.Store.Rows);
        Assert.Empty(f.Plan.Members);
        Assert.Equal([lan], f.Removed);
        Assert.Equal(WorkDayPlanStatus.Staffing, f.Plan.Status);
        Assert.Contains(f.Notices, n => n.Contains("Chưa đủ người"));
        Assert.Single(f.Audit.Added, e => e.Action == "WorkAssignment.Removed");
    }

    [Fact]
    public async Task A_person_who_checked_in_cannot_be_taken_off()
    {
        var f = new Fixture(required: 1, day: Today);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        f.Store.Attendance.Add(new Attendance { EmployeeId = f.Lan.Id, Date = Today, CheckInAt = Now });

        var result = await services.Staffing.RemoveMemberAsync(f.Plan.Id, lan.Id, null, default);

        Assert.Equal(MessageCodes.Labor07, result.Error!.Message.Code);
        Assert.Single(f.Store.Rows);
        Assert.Single(f.Plan.Members);
        Assert.Equal(WorkDayPlanStatus.Ready, f.Plan.Status);
    }

    [Fact]
    public async Task Raising_the_people_needed_makes_a_ready_plan_short_and_lowering_it_fills_it()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        var minh = f.Invited(f.Minh);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);

        var raised = await services.Staffing.SetRequiredPeopleAsync(f.Plan.Id, new SetWorkDayRequiredPeopleRequest(3, null), default);
        Assert.Equal((WorkDayPlanStatus.Staffing, 2), (raised.Value!.Status, raised.Value.Staffing.Missing));
        Assert.Equal(WorkDayMemberState.Unsuccessful, minh.State);

        var invalid = await services.Staffing.SetRequiredPeopleAsync(f.Plan.Id, new SetWorkDayRequiredPeopleRequest(0, null), default);
        Assert.Equal(ErrorKind.Validation, invalid.Error!.Kind);

        var lowered = await services.Staffing.SetRequiredPeopleAsync(f.Plan.Id, new SetWorkDayRequiredPeopleRequest(1, null), default);
        Assert.Equal(WorkDayPlanStatus.Ready, lowered.Value!.Status);
    }

    // ---- Inviting ----

    [Fact]
    public async Task Inviting_puts_people_on_the_plan_with_a_deadline_and_a_full_plan_takes_no_more()
    {
        var f = new Fixture(required: 1);
        var services = Build(f, Owner());

        var invited = await services.Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Lan.Id, f.Minh.Id], 60), default);

        Assert.True(invited.IsSuccess);
        Assert.All(f.Plan.Members, m => Assert.Equal((WorkDayMemberState.Invited, Now.AddMinutes(60)), (m.State, m.Deadline)));
        Assert.Equal(2, f.Plan.Members.Count);

        await services.Staffing.ConfirmAsync(f.Plan.Id, f.Plan.Members.First(m => m.EmployeeId == f.Lan.Id).Id, Confirm(), default);
        var full = await services.Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Nam.Id], null), default);

        Assert.Equal(ErrorKind.Conflict, full.Error!.Kind);
        Assert.Equal("PLAN_FULL", full.Error.Details!["reasonCode"]);
        Assert.DoesNotContain(f.Plan.Members, m => m.EmployeeId == f.Nam.Id);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(0)]
    public async Task The_deadline_is_fifteen_thirty_or_sixty_minutes(int minutes)
    {
        var f = new Fixture(required: 1);

        var result = await Build(f, Owner()).Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Lan.Id], minutes), default);

        Assert.Equal(ErrorKind.Validation, result.Error!.Kind);
        Assert.Empty(f.Plan.Members);
    }

    [Fact]
    public async Task An_invitation_that_ended_can_be_sent_again()
    {
        var f = new Fixture(required: 2);
        var expired = f.Invited(f.Lan);
        expired.State = WorkDayMemberState.Expired;
        var services = Build(f, Owner());

        await services.Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Lan.Id], 15), default);

        Assert.Single(f.Plan.Members);
        Assert.Equal((WorkDayMemberState.Invited, Now.AddMinutes(15)), (expired.State, expired.Deadline));
    }

    // ---- The invited employee answers in the app ----

    private static AnswerWorkDayInvitationRequest Accept() => new(true, null);

    [Fact]
    public async Task An_invited_employee_who_accepts_gets_the_assignment_of_the_day_and_the_person_in_charge_is_told()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        var assignment = Assert.Single(f.Store.Rows);
        Assert.Equal((f.Lan.Id, Tomorrow, f.Raft.Id, f.Job.Id, f.Plan.Id), (assignment.EmployeeId, assignment.Date, assignment.RaftId, assignment.JobTypeId, assignment.WorkDayPlanId));
        Assert.Equal((WorkDayMemberState.Accepted, assignment.Id), (lan.State, lan.WorkAssignmentId));
        Assert.Equal((WorkDayMemberState.Accepted, false, f.Plan.Code), (result.Value!.State, result.Value.CanAnswer, result.Value.PlanCode));
        Assert.Equal(WorkDayPlanStatus.Staffing, f.Plan.Status);
        Assert.Single(f.Notices, n => n.Contains("Có người nhận việc"));
        Assert.Single(f.Audit.Added, e => e.Action == "WorkDayPlan.MemberAccepted");
        Assert.Equal(1, f.Saves);
    }

    [Fact]
    public async Task The_acceptance_that_fills_the_plan_ends_the_other_invitations_and_only_says_the_plan_is_full()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan);
        f.Minh.AccountId = Guid.NewGuid();
        var minh = f.Invited(f.Minh);

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal(WorkDayMemberState.Accepted, result.Value!.State);
        Assert.Equal((WorkDayPlanStatus.Ready, WorkDayMemberState.Unsuccessful), (f.Plan.Status, minh.State));
        Assert.Contains(f.Notices, n => n.Contains("Đã đủ người"));
        Assert.Contains(f.Notices, n => n.Contains("Lời mời không thành công"));
        Assert.DoesNotContain(f.Notices, n => n.Contains("Có người nhận việc"));
    }

    [Fact]
    public async Task Declining_keeps_the_reason_and_gives_no_assignment()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(false, "  Bận việc nhà "), default);

        Assert.Equal((WorkDayMemberState.Declined, "Bận việc nhà"), (lan.State, lan.Reason));
        Assert.Equal(WorkDayMemberState.Declined, result.Value!.State);
        Assert.Empty(f.Store.Rows);
        Assert.Equal(WorkDayPlanStatus.Staffing, f.Plan.Status);
        Assert.Single(f.Notices, n => n.Contains("Có người từ chối"));
    }

    [Fact]
    public async Task An_answer_after_the_deadline_ends_the_invitation_as_unsuccessful_without_an_assignment()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan, Now.AddMinutes(-1));

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal((WorkDayMemberState.Unsuccessful, WorkDayMemberState.Unsuccessful), (lan.State, result.Value!.State));
        Assert.Empty(f.Store.Rows);
        Assert.Empty(f.Notices);
        Assert.Equal(1, f.Saves);
    }

    [Fact]
    public async Task The_same_answer_again_changes_nothing_and_another_answer_is_refused()
    {
        var f = new Fixture(required: 2);
        f.Invited(f.Lan);
        var services = Build(f, Worker(f.Lan));
        await services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        var again = await services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var changed = await services.Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(false, null), default);

        Assert.Equal(WorkDayMemberState.Accepted, again.Value!.State);
        Assert.Equal((MessageCodes.Gen09, "NOT_PENDING"), (changed.Error!.Message.Code, changed.Error.Details!["reasonCode"]));
        Assert.Single(f.Store.Rows);
        Assert.Equal(1, f.Saves);
    }

    [Fact]
    public async Task An_employee_answers_only_their_own_place_and_an_account_without_a_profile_cannot_answer()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);

        var other = await Build(f, Worker(f.Minh)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var nobody = await Build(f, Owner()).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var noAnswer = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(null, null), default);

        Assert.Equal((ErrorKind.NotFound, ErrorKind.Forbidden, ErrorKind.Validation), (other.Error!.Kind, nobody.Error!.Kind, noAnswer.Error!.Kind));
        Assert.Equal(WorkDayMemberState.Invited, lan.State);
        Assert.Empty(f.Store.Rows);
    }

    [Fact]
    public async Task An_employee_who_already_works_elsewhere_that_day_is_sent_to_the_person_in_charge()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        f.Store.Add(new WorkAssignment { EmployeeId = f.Lan.Id, Date = Tomorrow, RaftId = f.OtherRaft.Id, ZoneId = f.Zone.Id, JobTypeId = f.Job.Id });

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal("BUSY_ELSEWHERE", result.Error!.Details!["reasonCode"]);
        Assert.Equal(WorkDayMemberState.Invited, lan.State);
        Assert.Equal(f.OtherRaft.Id, f.Store.Rows.Single().RaftId);
        Assert.Equal(0, f.Saves);
    }

    [Fact]
    public async Task The_employee_lists_their_invitations_with_whether_they_can_still_answer()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan);
        var services = Build(f, Worker(f.Lan));

        var waiting = Assert.Single((await services.Staffing.MyInvitationsAsync(default)).Value!);
        Assert.Equal((f.Plan.Id, WorkDayMemberState.Invited, true, "Quản lý vùng", f.Raft.Code), (waiting.PlanId, waiting.State, waiting.CanAnswer, waiting.Responsible.Name, waiting.Raft!.Code));

        await services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var answered = Assert.Single((await services.Staffing.MyInvitationsAsync(default)).Value!);
        Assert.Equal((WorkDayMemberState.Accepted, false), (answered.State, answered.CanAnswer));
        Assert.Empty((await Build(f, Worker(f.Minh)).Staffing.MyInvitationsAsync(default)).Value!);
    }

    // ---- Expiry ----

    [Fact]
    public async Task The_expiry_ends_overdue_invitations_and_tells_the_person_in_charge_how_many_are_missing()
    {
        var f = new Fixture(required: 3);
        var overdue = f.Invited(f.Lan, Now.AddMinutes(-2));
        var waiting = f.Invited(f.Minh, Now.AddMinutes(5));
        var services = Build(f, Owner());

        var expired = await services.Expiry.ExpirePlanAsync(f.Plan.Id, default);

        Assert.Equal(1, expired);
        Assert.Equal((WorkDayMemberState.Expired, WorkDayMemberState.Invited), (overdue.State, waiting.State));
        Assert.Single(f.Notices, n => n.Contains("Lời mời hết hạn"));
        Assert.Equal(0, await services.Expiry.ExpirePlanAsync(f.Plan.Id, default));
        Assert.Single(f.Notices, n => n.Contains("Lời mời hết hạn"));
    }

    // ---- Following the line of a harvest plan ----

    private static (HarvestPlan Harvest, HarvestPlanLine Line) HarvestOf(Fixture f)
    {
        var line = new HarvestPlanLine { LineNumber = 1, Raft = f.Raft, RaftId = f.Raft.Id, WorkDayPlan = f.Plan };
        f.Plan.HarvestPlanLine = line;
        f.Plan.HarvestPlanLineId = line.Id;
        f.Plan.Kind = WorkDayPlanKind.Harvest;
        return (new HarvestPlan { Code = "KHT000001", Lines = [line] }, line);
    }

    [Fact]
    public async Task The_plan_and_its_people_move_with_the_line_to_the_new_day_and_raft()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        var (harvest, line) = HarvestOf(f);
        var newDate = Tomorrow.AddDays(2);

        var refused = await services.Link.FollowAsync(
            harvest, new DateTimeOffset(newDate.ToDateTime(new TimeOnly(7, 0)), TimeSpan.FromHours(7)), newDate, new Dictionary<Guid, Raft> { [line.Id] = f.OtherRaft }, default);

        Assert.Null(refused);
        Assert.Equal((newDate, f.OtherRaft.Id), (f.Plan.WorkDate, f.Plan.RaftId));
        var assignment = Assert.Single(f.Store.Rows);
        Assert.Equal((newDate, f.OtherRaft.Id, f.Plan.Id), (assignment.Date, assignment.RaftId, assignment.WorkDayPlanId));
    }

    [Fact]
    public async Task A_line_taken_out_cancels_its_plan_and_removes_the_assignments_of_people_who_did_not_check_in()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        var (harvest, _) = HarvestOf(f);

        var refused = await services.Link.FollowAsync(harvest, Now, Tomorrow, new Dictionary<Guid, Raft>(), default);

        Assert.Null(refused);
        Assert.Equal(WorkDayPlanStatus.Cancelled, f.Plan.Status);
        Assert.Null(f.Plan.HarvestPlanLineId);
        Assert.Empty(f.Store.Rows);
        Assert.Null(lan.WorkAssignmentId);
    }

    [Fact]
    public async Task A_day_change_is_refused_when_someone_on_the_plan_checked_in()
    {
        var f = new Fixture(required: 1, day: Today);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        f.Store.Attendance.Add(new Attendance { EmployeeId = f.Lan.Id, Date = Today, CheckInAt = Now });
        var (harvest, line) = HarvestOf(f);

        var refused = await services.Link.FollowAsync(harvest, Now, Tomorrow, new Dictionary<Guid, Raft> { [line.Id] = f.Raft }, default);

        Assert.Equal(MessageCodes.Labor07, refused!.Message.Code);
        Assert.Equal(Today, f.Plan.WorkDate);
        Assert.Equal(Today, f.Store.Rows.Single().Date);
    }

    // ---- The person in charge and the people needed of a line ----

    private static Account ActiveOwner(Fixture f, string name)
    {
        var account = new Account { DisplayName = name, StatusId = StatusIds.Account.Active };
        f.Owners.Add(account.Id);
        f.Accounts.Add(account);
        return account;
    }

    [Fact]
    public async Task A_line_takes_the_owner_named_in_charge_and_the_people_needed_on_its_open_plan()
    {
        var f = new Fixture(required: 1);
        var (harvest, _) = HarvestOf(f);
        var named = ActiveOwner(f, "Chủ hợp tác xã");

        await Build(f, Owner()).Link.EnsurePlansAsync(harvest, new Dictionary<int, HarvestLineStaffing> { [1] = new(4, named.Id) }, default);

        Assert.Equal((4, named.Id, named), (f.Plan.RequiredPeople, f.Plan.ResponsibleAccountId, f.Plan.ResponsibleAccount));
    }

    [Fact]
    public async Task A_line_that_names_nobody_keeps_its_person_in_charge()
    {
        var f = new Fixture(required: 1);
        var (harvest, _) = HarvestOf(f);
        var before = f.Plan.ResponsibleAccountId;

        await Build(f, Owner()).Link.EnsurePlansAsync(harvest, new Dictionary<int, HarvestLineStaffing> { [1] = new(2, null) }, default);

        Assert.Equal((2, before), (f.Plan.RequiredPeople, f.Plan.ResponsibleAccountId));
    }

    [Fact]
    public async Task A_finished_plan_keeps_its_person_in_charge()
    {
        var f = new Fixture(required: 1);
        f.Plan.Status = WorkDayPlanStatus.Completed;
        var (harvest, _) = HarvestOf(f);
        var named = ActiveOwner(f, "Chủ hợp tác xã");
        var before = f.Plan.ResponsibleAccountId;

        await Build(f, Owner()).Link.EnsurePlansAsync(harvest, new Dictionary<int, HarvestLineStaffing> { [1] = new(4, named.Id) }, default);

        Assert.Equal((1, before), (f.Plan.RequiredPeople, f.Plan.ResponsibleAccountId));
    }

    [Fact]
    public async Task Only_an_active_owner_or_a_manager_of_the_zone_may_be_in_charge_of_a_line()
    {
        var f = new Fixture(required: 1);
        var owner = ActiveOwner(f, "Chủ hợp tác xã");
        var stranger = new Account { DisplayName = "Người lạ", StatusId = StatusIds.Account.Active };
        f.Accounts.Add(stranger);
        var gone = ActiveOwner(f, "Chủ đã khóa");
        gone.StatusId = StatusIds.Account.Locked;
        var link = Build(f, Owner()).Link;

        Assert.Same(owner, await link.InChargeOfHarvestAsync(f.Zone.Id, owner.Id, default));
        Assert.Null(await link.InChargeOfHarvestAsync(f.Zone.Id, stranger.Id, default));
        Assert.Null(await link.InChargeOfHarvestAsync(f.Zone.Id, gone.Id, default));
    }
}
