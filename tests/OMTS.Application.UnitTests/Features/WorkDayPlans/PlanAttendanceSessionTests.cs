using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Models;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.Workforce;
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
/// checked out of one plan cannot check in on another the same day, and one who has starts a new session on the next plan. The session, location and evidence rules are in the other part of the class.
/// </summary>
public sealed partial class PlanAttendanceSessionTests
{
    // Business day 18/11/2026, 09:00 (UTC+7); the plans are today.
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 6, 0, 0, TimeSpan.FromHours(7));
    private static readonly DateOnly Today = new(2026, 11, 18);

    // The point of the work: a raft off Hon Khoai. A tenth of a degree of latitude is about 111 m, so 0.0009 is about 100 m.
    private const decimal OriginLat = 10.0000m;
    private const decimal OriginLng = 106.0000m;

    private sealed class Catalog : IStatusCatalog
    {
        public string CodeOf(int statusId) => $"S{statusId}";

        public string DisplayNameOf(int statusId) => $"Status {statusId}";
    }

    /// <summary>
    /// The unit of work the services save through: it counts the saves, can fail the next one with a duplicate, forgets what was not saved on a discard and puts the attendance and the scans back when a
    /// transaction is rolled back.
    /// </summary>
    private sealed class CountingUnitOfWork(World w) : IUnitOfWork
    {
        public bool InTransaction { get; private set; }

        /// <summary>The next save throws this (a unique index lost to a parallel request) and is not counted.</summary>
        public Exception? FailNextSave { get; set; }

        /// <summary>How many saves go through before <see cref="FailNextSave"/> is thrown.</summary>
        public int SkipBeforeFailure { get; set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (FailNextSave is { } failure && SkipBeforeFailure-- <= 0)
            {
                FailNextSave = null;
                throw failure;
            }

            w.Sessions.Unsaved.Clear();
            return Task.FromResult(++w.Saves);
        }

        public Task ReloadAsync(object entity, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void DiscardChanges() => w.Sessions.DropUnsaved();

        public void ExpectRowVersion(OMTS.Domain.Common.AuditableEntity entity, byte[] rowVersion)
        {
        }

        public void MarkChanged(OMTS.Domain.Common.AuditableEntity entity)
        {
        }

        public async Task<T> ExecuteInTransactionAsync<T>(Func<Task<T>> work, Func<T, bool>? commitWhen = null, CancellationToken cancellationToken = default)
        {
            var (attendance, attempts) = (w.Store.Attendance.ToList(), w.Sessions.Attempts.ToList());
            InTransaction = true;
            try
            {
                var result = await work();
                if (commitWhen is not null && !commitWhen(result))
                {
                    w.Store.Attendance.Clear();
                    w.Store.Attendance.AddRange(attendance);
                    w.Sessions.Attempts.Clear();
                    w.Sessions.Attempts.AddRange(attempts);
                }

                return result;
            }
            finally
            {
                InTransaction = false;
            }
        }
    }

    /// <summary>The device hasher of the tests: a keyed hash that is not the id.</summary>
    private sealed class FakeDeviceHasher : IAttendanceDeviceHasher
    {
        public string Hash(string deviceId) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("test-key:" + deviceId))).ToLowerInvariant();
    }

    /// <summary>The scan limit of the tests: everything passes until <see cref="Denied"/> is set.</summary>
    private sealed class FakeThrottle : IAttendanceScanThrottle
    {
        public bool Denied { get; set; }

        public bool TryAcquire(Guid employeeId) => !Denied;
    }

    /// <summary>The sessions and the scans kept in memory.</summary>
    private sealed class SessionStore(World w) : IAttendanceSessionRepository
    {
        public List<AttendanceSession> Sessions { get; } = [];
        public List<AttendanceScanAttempt> Attempts { get; } = [];

        /// <summary>The scans added and not saved yet: a discard forgets them.</summary>
        public List<AttendanceScanAttempt> Unsaved { get; } = [];

        public void DropUnsaved()
        {
            Attempts.RemoveAll(Unsaved.Contains);
            Unsaved.Clear();
        }

        public Task<int> ClearCoordinatesBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
        {
            var changed = 0;
            foreach (var scan in Attempts.Where(a => a.At < cutoff && a.Latitude is not null))
            {
                (scan.Latitude, scan.Longitude) = (null, null);
                changed++;
            }

            return Task.FromResult(changed);
        }

        public Task<AttendanceSession?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Sessions.FirstOrDefault(s => s.Id == id));

        public Task<AttendanceSession?> FindUnclosedAsync(Guid planId, bool isCheckIn, CancellationToken cancellationToken) =>
            Task.FromResult(Sessions.FirstOrDefault(s => s.WorkDayPlanId == planId && s.IsCheckIn == isCheckIn && s.ClosedAt is null));

        public Task<IReadOnlyList<AttendanceScanAttempt>> ListOfSessionAsync(Guid sessionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AttendanceScanAttempt>>(Attempts.Where(a => a.SessionId == sessionId).OrderBy(a => a.At).ToList());

        public Task<bool> DeviceUsedByAnotherAsync(Guid sessionId, string deviceHash, Guid employeeId, CancellationToken cancellationToken) =>
            Task.FromResult(Attempts.Any(a => a.SessionId == sessionId && a.DeviceHash == deviceHash && a.Outcome == AttendanceScanOutcome.Accepted && a.EmployeeId != employeeId));

        public Task<AttendanceScanAttempt?> GetAttemptAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Attempts.FirstOrDefault(a => a.Id == id));

        public Task<IReadOnlyList<AttendanceScanAttempt>> ListRefusedOfPlanAsync(Guid employeeId, Guid planId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AttendanceScanAttempt>>(
                Attempts.Where(a => a.EmployeeId == employeeId && a.WorkDayPlanId == planId && a.Outcome == AttendanceScanOutcome.Refused).OrderBy(a => a.At).ToList());

        public Task<IReadOnlyList<AttendanceScanAttempt>> ListForSheetAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AttendanceScanAttempt>>(Attempts.Where(a => employeeIds.Contains(a.EmployeeId) && a.Date >= from && a.Date <= to).ToList());

        public Task<IReadOnlyList<EmployeeRequest>> ListApprovedWithScanAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EmployeeRequest>>([]);

        public void Add(AttendanceSession session) => Sessions.Add(session);

        public void Add(AttendanceScanAttempt attempt)
        {
            attempt.Employee = w.Everyone.First(e => e.Id == attempt.EmployeeId);
            attempt.Session = Sessions.First(s => s.Id == attempt.SessionId);
            Attempts.Add(attempt);
            Unsaved.Add(attempt);
        }
    }

    private sealed class World
    {
        public FarmingZone Zone { get; } = new() { Code = "KV01", StatusId = StatusIds.Usage.InUse };
        public Raft Raft { get; }
        public Account LanAccount { get; } = new() { DisplayName = "Lan", ZaloAccountId = "z-lan" };
        public Account BaoAccount { get; } = new() { DisplayName = "Bảo", ZaloAccountId = "z-bao" };
        public Employee Lan { get; }
        public Employee Bao { get; }
        public Employee Caller { get; set; }
        public Guid SignedInAccountId { get; set; }
        public IReadOnlyList<Employee> Everyone { get; }
        public JobType Job { get; } = new() { Name = "Việc thả giống", StatusId = StatusIds.Usage.InUse, PlanKind = WorkDayPlanKind.Seeding };
        public AssignmentStore Store { get; }
        public SessionStore Sessions { get; }
        public Cooperative Cooperative { get; } = new();
        public Account Owner { get; } = new() { DisplayName = "Chủ HTX", ZaloAccountId = "z-owner" };
        public MutableTimeProvider Clock { get; } = new(Start);
        public WorkDayPlan Morning { get; }
        public WorkDayPlan Afternoon { get; }
        public Dictionary<string, PlanAttendanceCodeContent> Codes { get; } = [];
        public FakeAuditEventRepository Audit { get; } = new();
        public int Saves { get; set; }
        public CountingUnitOfWork Unit { get; }
        public FakeThrottle Throttle { get; } = new();
        public FakeDeviceHasher Hasher { get; } = new();

        /// <summary>How many times Zalo was asked for a position, and whether one of them was inside a transaction.</summary>
        public int ZaloLocationCalls { get; set; }
        public bool ZaloCalledInTransaction { get; set; }

        /// <summary>The Zalo access token of the caller: the Zalo user id of the account behind it.</summary>
        public string CallerToken => Caller == Lan ? "fake:z-lan" : "fake:z-bao";

        public World()
        {
            Lan = new Employee { Code = "NV001", FullName = "Lan", StatusId = StatusIds.Employee.Working, AccountId = LanAccount.Id };
            Bao = new Employee { Code = "NV002", FullName = "Bảo", StatusId = StatusIds.Employee.Working, AccountId = BaoAccount.Id, PhoneNumber = "0912345678" };
            Unit = new CountingUnitOfWork(this);
            Raft = new Raft { Code = "B01", ZoneId = Zone.Id, Zone = Zone, StatusId = StatusIds.Usage.InUse };
            Everyone = [Lan, Bao];
            Caller = Lan;
            SignedInAccountId = Owner.Id;
            Store = new(Everyone, [Raft], Job);
            Sessions = new(this);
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

        /// <summary>The person is a confirmed member of the plan with an assignment of it; <paramref name="startsAt"/> null makes it the first of the day.</summary>
        public WorkAssignment AddMember(WorkDayPlan plan, DateTimeOffset? startsAt, Employee? who = null)
        {
            who ??= Lan;
            var row = new WorkAssignment { EmployeeId = who.Id, Date = Today, RaftId = Raft.Id, ZoneId = Zone.Id, JobTypeId = Job.Id, WorkDayPlanId = plan.Id, StartsAt = startsAt };
            Store.Add(row);
            row.WorkDayPlan = plan;
            plan.Members.Add(new WorkDayPlanMember { Plan = plan, PlanId = plan.Id, Employee = who, EmployeeId = who.Id, State = WorkDayMemberState.Accepted, WorkAssignmentId = row.Id });
            return row;
        }

        public IUnitOfWork Uow() => Unit;

        /// <summary>The session of the plan for the action that is open now, opened here (at the point of the work, by the Owner) when there is none.</summary>
        public AttendanceSession SessionFor(WorkDayPlan plan, bool isCheckIn)
        {
            var now = Clock.GetUtcNow();
            if (Sessions.Sessions.FirstOrDefault(s => s.WorkDayPlanId == plan.Id && s.IsCheckIn == isCheckIn && s.ClosedAt is null) is { } existing)
            {
                if (existing.IsOpenAt(now))
                {
                    return existing;
                }

                existing.ClosedAt = existing.ExpiresAt;
            }

            var session = new AttendanceSession
            {
                WorkDayPlanId = plan.Id, WorkDayPlan = plan, IsCheckIn = isCheckIn, OpenedByAccountId = Owner.Id, OpenedAt = now, ExpiresAt = now.AddMinutes(15),
                OriginLatitude = OriginLat, OriginLongitude = OriginLng, LocationSource = AttendanceLocationSource.Zalo, RadiusMeters = 150, GpsAllowanceMeters = 50, RequireLocation = true,
            };
            Sessions.Add(session);
            return session;
        }
    }

    private static WorkDayPlanAttendanceService Build(World w) => Build(w, out _);

    private static WorkDayPlanAttendanceService Build(World w, out AttendanceRecordingService recording)
    {
        var plans = new[] { w.Morning, w.Afternoon };
        var plansStub = StubProxy.Create<IWorkDayPlanRepository>(h =>
        {
            h["GetForEditAsync"] = a => plans.FirstOrDefault(p => p.Id == (Guid)a[0]!);
            h["VoucherCodesAsync"] = _ => (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();
            h["RecordsOfAsync"] = _ => (IReadOnlyDictionary<Guid, WorkDayPlanRecordRow>)new Dictionary<Guid, WorkDayPlanRecordRow>();
        });
        // The Owner signs in and opens the sessions; while a scan runs, the account of the scanning employee is the one signed in.
        var user = StubProxy.Create<ICurrentUser>(h => h["get_AccountId"] = _ => (Guid?)w.SignedInAccountId);
        var uow = w.Uow();
        var catalog = new Catalog();
        var audit = new AuditLogService(w.Audit, user, catalog, w.Clock);
        var payPeriods = new PayPeriodLock(StubProxy.Create<IPayrollRepository>(h => h["ListEndingOnOrAfterAsync"] = _ => (IReadOnlyList<Payroll>)new List<Payroll>()), catalog, uow);
        var gates = new WorkDayPlanGates(Options.Create(new WorkPlanOptions()), plansStub, audit, uow, w.Clock);
        recording = new AttendanceRecordingService(
            w.Store, w.Store, StubProxy.Create<IWorkEmployeeReader>(h => h["GetForWorkAsync"] = a => (IReadOnlyList<Employee>)w.Everyone.Where(e => ((IReadOnlyCollection<Guid>)a[0]!).Contains(e.Id)).ToList()),
            StubProxy.Create<IEmployeeRequestRepository>(_ => { }), plansStub, gates, null!, payPeriods, null!, catalog, user, audit, uow, w.Clock);
        var codes = StubProxy.Create<IPlanAttendanceCodes>(h =>
        {
            h["Read"] = a => w.Codes.GetValueOrDefault((string)a[0]!);
            h["Issue"] = a => new PlanAttendanceCode($"code-{(Guid)a[1]!:N}-{w.Clock.GetUtcNow().ToUnixTimeSeconds()}", w.Clock.GetUtcNow().Add(IPlanAttendanceCodes.Lifetime));
        });
        var employees = StubProxy.Create<IEmployeeRepository>(h =>
        {
            h["GetByAccountIdAsync"] = a => w.Everyone.FirstOrDefault(e => e.AccountId == (Guid)a[0]!);
            h["GetByIdAsync"] = a => w.Everyone.FirstOrDefault(e => e.Id == (Guid)a[0]!);
        });
        var accounts = StubProxy.Create<IAccountRepository>(h =>
        {
            h["GetByIdAsync"] = a => new[] { w.Owner, w.LanAccount, w.BaoAccount }.FirstOrDefault(x => x.Id == (Guid)a[0]!);
            h["GetDisplayNamesAsync"] = _ => (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string> { [w.Owner.Id] = w.Owner.DisplayName };
        });
        var cooperatives = StubProxy.Create<ICooperativeRepository>(h => h["GetCurrentAsync"] = _ => w.Cooperative);
        var zalo = StubProxy.Create<IZaloOpenApi>(h =>
        {
            h["GetUserIdAsync"] = a => ZaloLookup.Found(((string)a[0]!)["fake:".Length..]);
            h["GetLocationAsync"] = a =>
            {
                w.ZaloLocationCalls++;
                w.ZaloCalledInTransaction |= w.Unit.InTransaction;
                return Locate((string)a[1]!);
            };
        });
        var cache = new PermissionCache(new MemoryCache(new MemoryCacheOptions()));
        cache.Set(cache.KeyFor(w.Owner.Id), new AccountAccess(w.Owner.Id, SubjectType.CooperativeOwner, false, []));
        var permissions = new PermissionService(accounts, StubProxy.Create<IAccessGrantRepository>(_ => { }), StubProxy.Create<IFarmingZoneRepository>(_ => { }), cache);
        var access = new WorkDayPlanAccess(new WorkPlanAccessService(user, permissions), plansStub, accounts, StubProxy.Create<IZoneRecipientQuery>(_ => { }));
        var views = new WorkDayPlanViews(accounts, plansStub, access, w.Clock, w.Store, w.Store, w.Sessions);
        return new WorkDayPlanAttendanceService(
            plansStub, w.Store, access, views, recording, codes, employees, user, w.Clock, w.Sessions, cooperatives, new AttendanceLocationResolver(zalo, accounts), accounts, audit, uow, w.Hasher, w.Throttle);
    }

    /// <summary>The Zalo stand-in: the location token is "lat,lng", "down" is Zalo not answering, anything else a token Zalo does not accept.</summary>
    private static ZaloLocationLookup Locate(string token)
    {
        if (token == "down")
        {
            return new ZaloLocationLookup(ZaloLookupOutcome.Unavailable);
        }

        var parts = token.Split(',');
        return parts.Length == 2 && decimal.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var lat) && decimal.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var lng)
            ? new ZaloLocationLookup(ZaloLookupOutcome.Found, lat, lng)
            : ZaloLocationLookup.Rejected;
    }

    /// <summary>A location token for a scan <paramref name="metersNorth"/> metres north of the point of the work (a degree of latitude is about 111,195 m).</summary>
    private static string NorthOfOrigin(double metersNorth) =>
        ((double)OriginLat + metersNorth / 111_195d).ToString("F6", System.Globalization.CultureInfo.InvariantCulture) + "," + OriginLng.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Task<Result<PlanAttendanceScanned>> Scan(WorkDayPlanAttendanceService service, World w, WorkDayPlan plan, bool checkIn) =>
        Scan(service, w, plan, checkIn, NorthOfOrigin(0), Guid.NewGuid().ToString());

    private static Task<Result<PlanAttendanceScanned>> Scan(WorkDayPlanAttendanceService service, World w, WorkDayPlan plan, bool checkIn, string? locationToken, string? deviceId)
    {
        var session = w.SessionFor(plan, checkIn);
        var code = $"{plan.Code}-{(checkIn ? "in" : "out")}";
        w.Codes[code] = new PlanAttendanceCodeContent(plan.Id, checkIn, session.Id);
        return ScanAs(service, w, new ScanPlanAttendance(code, locationToken is null ? null : w.CallerToken, locationToken, deviceId));
    }

    /// <summary>The scan of a code by the caller, signed in with the account linked to their employee profile.</summary>
    private static async Task<Result<PlanAttendanceScanned>> ScanAs(WorkDayPlanAttendanceService service, World w, ScanPlanAttendance entry)
    {
        w.SignedInAccountId = w.Caller.AccountId!.Value;
        try
        {
            return await service.ScanAsync(entry, default);
        }
        finally
        {
            w.SignedInAccountId = w.Owner.Id;
        }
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
