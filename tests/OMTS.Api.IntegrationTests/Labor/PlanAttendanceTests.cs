using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Jobs;
using Microsoft.Extensions.DependencyInjection;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Employees.EmployeeRequests;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;
using static OMTS.Api.IntegrationTests.Labor.WorkTestKit;

namespace OMTS.Api.IntegrationTests.Labor;

/// <summary>
/// Điểm danh theo kế hoạch ngày làm (owner decision of 29/11/2026): the person in charge of the plan shows a QR code for the check-in or for the check-out, the confirmed
/// people of the plan scan it in the employee app, and the person in charge records the time by hand for one who cannot scan.
/// </summary>
public class PlanAttendanceTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string Plans = "/api/work-day-plans";

    private sealed record Planned(WorkSetup S, Guid Mine, HttpClient MineClient, Guid Other, Guid PlanId, Guid MineMember, Guid OtherMember);

    // A plan of today on the raft, in charge of the Zone Manager, with two confirmed people whose assignments are of the plan.
    private async Task<Planned> PlannedAsync(WorkDayPlanStatus status = WorkDayPlanStatus.Locked, int dayOffset = 0)
    {
        var s = await SetupWorkAsync(factory);
        var (mine, mineClient) = await AddLinkedEmployeeAsync(s);
        await LinkZaloAsync(mine, mineClient);
        var other = await AddEmployeeAsync(s);
        var rows = await AssignTodayAsync(s, s.Raft, s.Harvest, mine, other);
        var managerId = (await (await s.Manager.GetAsync("/api/me")).BodyAsync(HttpStatusCode.OK)).GetProperty("accountId").GetGuid();
        var plan = new WorkDayPlan
        {
            Code = "KNL" + NewCode()[..8], Kind = WorkDayPlanKind.Seeding, Status = status, WorkDate = Today().AddDays(dayOffset), ZoneId = s.Zone.Id, RaftId = s.Raft.Id,
            CreatorAccountId = managerId, ResponsibleAccountId = managerId, RequiredPeople = 2, ClientOperationId = Guid.NewGuid(),
        };
        var members = new[] { (mine, RowId(rows, mine)), (other, RowId(rows, other)) }.Select(x => new WorkDayPlanMember
        {
            Plan = plan, EmployeeId = x.Item1, State = WorkDayMemberState.Accepted, InvitedAt = DateTimeOffset.UtcNow, RespondedAt = DateTimeOffset.UtcNow, WorkAssignmentId = x.Item2,
        }).ToArray();
        await factory.UseDbAsync(db => db.AddRange([plan, .. members]));
        foreach (var member in members)
        {
            await factory.UpdateAsync<WorkAssignment>(member.WorkAssignmentId!.Value, a => a.WorkDayPlanId = plan.Id);
        }

        return new Planned(s, mine, mineClient, other, plan.Id, members[0].Id, members[1].Id);
    }

    // The point of the work and the position of the people near it: a tenth of a degree of latitude is about 11 km, so 0.0005 is about 55 m.
    private const double Lat = 10.0, Lng = 106.0;

    // The Zalo access token of each linked client: an employee scans with the Zalo user their account is linked to.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, string> ZaloTokens = new();

    /// <summary>Links the account of the employee to a Zalo user and remembers the access token the client scans with.</summary>
    private async Task LinkZaloAsync(Guid employeeId, HttpClient client)
    {
        var accountId = await factory.QueryAsync(db => db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => e.AccountId!.Value).SingleAsync());
        var zaloId = "z" + Guid.NewGuid().ToString("N")[..12];
        await factory.UpdateAsync<Account>(accountId, a => a.ZaloAccountId = zaloId);
        ZaloTokens.AddOrUpdate(client, "fake:" + zaloId);
    }

    private static string Where(double metersNorth = 0) =>
        "fake:" + (Lat + metersNorth / 111_195d).ToString("F6", System.Globalization.CultureInfo.InvariantCulture) + "," + Lng.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Opens the session of the plan for the action from the web (the browser position) as the caller; an open one is kept.</summary>
    private static async Task<JsonElement> OpenSessionAsync(HttpClient client, Guid planId, string action)
    {
        var opened = await client.PostAsJsonAsync($"{Plans}/{planId}/attendance-sessions", new { action, browserLocation = new { lat = Lat, lng = Lng, accuracy = 10 } });
        return opened.StatusCode == HttpStatusCode.Conflict
            ? (await (await client.GetAsync($"{Plans}/{planId}/attendance-sessions/current?action={action}")).BodyAsync(HttpStatusCode.OK)).GetProperty("session")
            : (await opened.BodyAsync(HttpStatusCode.Created)).GetProperty("session");
    }

    /// <summary>The code of the open session of the plan (the session is opened first when it is not).</summary>
    private static async Task<JsonElement> CodeAsync(HttpClient client, Guid planId, string action)
    {
        await OpenSessionAsync(client, planId, action);
        return await (await client.GetAsync($"{Plans}/{planId}/attendance-code?action={action}")).BodyAsync(HttpStatusCode.OK);
    }

    private static Task<List<string>> Fields(HttpResponseMessage response) => Sales.PurchaseRequestTestKit.InvalidFieldsAsync(response);

    private static Task<HttpResponseMessage> ScanAsync(HttpClient employee, string? code, double metersNorth = 0, string? deviceId = null) =>
        employee.PostAsJsonAsync($"{Plans}/attendance-scans", new { code, zaloAccessToken = ZaloTokens.TryGetValue(employee, out var token) ? token : "fake:zalo-user", locationToken = Where(metersNorth), deviceId = deviceId ?? Guid.NewGuid().ToString() });

    private Task<Attendance> AttendanceOfAsync(Guid employeeId) => factory.QueryAsync(db => db.Attendances.AsNoTracking().SingleAsync(a => a.EmployeeId == employeeId && a.Date == Today()));

    [Fact]
    public async Task The_person_in_charge_shows_a_check_in_code_then_a_check_out_code_and_the_people_of_the_plan_scan_them()
    {
        var p = await PlannedAsync();

        var checkIn = await CodeAsync(p.S.Manager, p.PlanId, "CheckIn");
        Assert.Equal(("CheckIn", 30), (checkIn.Str("action"), checkIn.GetProperty("lifetimeSeconds").GetInt32()));
        var scanned = await (await ScanAsync(p.MineClient, checkIn.Str("code"))).BodyAsync(HttpStatusCode.OK);

        Assert.Equal(("CheckIn", p.PlanId), (scanned.Str("action"), scanned.GetProperty("planId").GetGuid()));
        Assert.Equal(0, scanned.GetProperty("distanceMeters").GetInt32());
        var record = await AttendanceOfAsync(p.Mine);
        Assert.Equal(AttendanceMethod.PlanCode, record.CheckInMethod);
        Assert.NotNull(record.CheckInRecordedByAccountId);
        // The same code again does not record a second check-in.
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(p.MineClient, checkIn.Str("code"))).StatusCode);

        var plan = await (await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}")).BodyAsync(HttpStatusCode.OK);
        Assert.Equal("InProgress", plan.Str("status"));
        Assert.True(plan.GetProperty("allowed").GetProperty("canTakeAttendance").GetBoolean());
        var mine = plan.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("employeeId").GetGuid() == p.Mine);
        Assert.NotEqual(JsonValueKind.Null, mine.GetProperty("checkInAt").ValueKind);
        Assert.Equal("PlanCode", mine.Str("checkInMethod"));
        Assert.Equal(("Browser", false), (mine.GetProperty("checkInEvidence").Str("locationSource"), mine.GetProperty("suspicious").GetBoolean()));

        var checkOut = await CodeAsync(p.S.Manager, p.PlanId, "CheckOut");
        Assert.Equal("CheckOut", (await (await ScanAsync(p.MineClient, checkOut.Str("code"))).BodyAsync(HttpStatusCode.OK)).Str("action"));
        Assert.Equal(AttendanceMethod.PlanCode, (await AttendanceOfAsync(p.Mine)).CheckOutMethod);
    }

    [Fact]
    public async Task Only_the_person_in_charge_or_the_owner_shows_a_code_on_the_day_of_a_plan_that_has_its_people()
    {
        var p = await PlannedAsync();
        var otherManager = await ManagerAsync(factory, p.S.Zone);

        Assert.Equal(HttpStatusCode.Forbidden, (await otherManager.GetAsync($"{Plans}/{p.PlanId}/attendance-code?action=CheckIn")).StatusCode);
        await CodeAsync(p.S.Owner, p.PlanId, "CheckIn");
        Assert.Equal(["Action"], await Fields(await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}/attendance-code?action=Later")));
        // The plan is not there for a person who only works on it, and an account with no employee profile scans none.
        Assert.Equal(HttpStatusCode.NotFound, (await p.MineClient.GetAsync($"{Plans}/{p.PlanId}/attendance-code?action=CheckIn")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ScanAsync(p.S.Manager, "OMTS-PLAN")).StatusCode);

        // A plan whose team is not locked yet shows no code, short of people or full.
        foreach (var notLocked in new[] { WorkDayPlanStatus.Staffing, WorkDayPlanStatus.Ready })
        {
            var staffing = await PlannedAsync(notLocked);
            var refused = await staffing.S.Manager.GetAsync($"{Plans}/{staffing.PlanId}/attendance-code?action=CheckIn");
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("PLAN_NOT_LOCKED", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());
        }

        var tomorrow = await PlannedAsync(dayOffset: 1);
        Assert.Equal(["Date (today only)"], await Fields(await tomorrow.S.Manager.GetAsync($"{Plans}/{tomorrow.PlanId}/attendance-code?action=CheckIn")));
    }

    [Fact]
    public async Task Nothing_starts_a_plan_that_is_not_locked_not_a_crew_start_and_not_a_time_on_the_attendance_sheet()
    {
        var p = await PlannedAsync(WorkDayPlanStatus.Ready);
        var plan = await factory.QueryAsync(db => db.Set<WorkDayPlan>().AsNoTracking().SingleAsync(x => x.Id == p.PlanId));

        var crew = await p.S.Manager.PostAsJsonAsync($"{Workforce}/crew-start", new { raftId = p.S.Raft.Id, startTime = "00:00", reason = "Tôi đến muộn", employeeIds = new[] { p.Mine, p.Other } });
        var card = await p.S.Owner.PutAsJsonAsync("/api/attendance/cards", new { employeeId = p.Mine, date = Day(Today()), planId = p.PlanId, mark = "Present", checkIn = "00:00", reason = "Nhập tay" });

        foreach (var refused in new[] { crew, card })
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var body = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("PLAN_NOT_LOCKED", body.GetProperty("reasonCode").GetString());
            Assert.Equal((p.PlanId, plan.Code), (body.GetProperty("planId").GetGuid(), body.GetProperty("planCode").GetString()));
            Assert.Contains("chưa chốt lịch. Hãy chốt lịch trước.", body.GetProperty("detail").GetString());
        }

        Assert.Equal(WorkDayPlanStatus.Ready, (await factory.QueryAsync(db => db.Set<WorkDayPlan>().AsNoTracking().SingleAsync(x => x.Id == p.PlanId))).Status);
        Assert.Equal(0, await factory.QueryAsync(db => db.Attendances.CountAsync(a => a.Date == Today() && (a.EmployeeId == p.Mine || a.EmployeeId == p.Other))));

        // Locked, the same time is taken and the plan starts.
        Assert.Equal(HttpStatusCode.OK, (await p.S.Owner.PostAsJsonAsync($"{Plans}/{p.PlanId}/lock", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await p.S.Owner.PutAsJsonAsync("/api/attendance/cards", new { employeeId = p.Mine, date = Day(Today()), planId = p.PlanId, mark = "Present", checkIn = "00:00", reason = "Nhập tay" })).StatusCode);
        Assert.Equal(WorkDayPlanStatus.InProgress, (await factory.QueryAsync(db => db.Set<WorkDayPlan>().AsNoTracking().SingleAsync(x => x.Id == p.PlanId))).Status);
    }

    [Fact]
    public async Task A_time_typed_on_the_sheet_for_a_past_day_still_starts_a_plan_that_was_never_locked()
    {
        var p = await PlannedAsync(WorkDayPlanStatus.Ready, dayOffset: -1);
        var yesterday = Today().AddDays(-1);

        var card = await p.S.Owner.PutAsJsonAsync("/api/attendance/cards", new { employeeId = p.Mine, date = Day(yesterday), planId = p.PlanId, mark = "Present", checkIn = "06:00", checkOut = "10:00", reason = "Nhập bù" });

        Assert.Equal(HttpStatusCode.OK, card.StatusCode);
        Assert.Equal(WorkDayPlanStatus.InProgress, (await factory.QueryAsync(db => db.Set<WorkDayPlan>().AsNoTracking().SingleAsync(x => x.Id == p.PlanId))).Status);
    }

    [Fact]
    public async Task A_code_that_is_not_current_or_a_person_not_on_the_plan_is_refused_and_the_person_in_charge_records_by_hand()
    {
        var p = await PlannedAsync();
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code")!;
        var (_, strangerClient) = await AddLinkedEmployeeAsync(p.S);

        Assert.Equal("MSG-LABOR-13", await (await ScanAsync(p.MineClient, "not a code")).ErrorCodeAsync());
        Assert.Equal("MSG-LABOR-13", await (await ScanAsync(p.MineClient, code[..^1] + (code[^1] == '0' ? '1' : '0'))).ErrorCodeAsync());
        Assert.Equal(["Plan member"], await Fields(await ScanAsync(strangerClient, code)));

        var plan = await (await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/members/{p.OtherMember}/check-in", null)).BodyAsync(HttpStatusCode.OK);

        var other = plan.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("employeeId").GetGuid() == p.Other);
        Assert.Equal("Manual", other.Str("checkInMethod"));
        Assert.Equal(AttendanceMethod.Manual, (await AttendanceOfAsync(p.Other)).CheckInMethod);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await ManagerAsync(factory, p.S.Zone)).PostAsync($"{Plans}/{p.PlanId}/members/{p.OtherMember}/check-out", null)).StatusCode);
        (await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/members/{p.OtherMember}/check-out", null)).EnsureSuccessStatusCode();
        Assert.Equal(AttendanceMethod.Manual, (await AttendanceOfAsync(p.Other)).CheckOutMethod);

        // A person invited but not confirmed is not checked in by hand.
        await factory.UpdateAsync<WorkDayPlanMember>(p.MineMember, m => m.State = WorkDayMemberState.Invited);
        Assert.Equal(["Plan member"], await Fields(await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/members/{p.MineMember}/check-in", null)));
    }

    // The Mini App signs in with the account: a person whose account is linked to the employee profile scans with it.
    [Fact]
    public async Task A_person_whose_account_is_linked_to_the_profile_scans_from_the_mini_app()
    {
        var p = await PlannedAsync();
        var employeeId = await AddEmployeeAsync(p.S);
        var account = await factory.AddAccountAsync(NewCode(), Password, SubjectType.Staff);
        await factory.GrantAsync(account, StaffRole.Employee, p.S.Zone);
        await factory.UpdateAsync<Employee>(employeeId, e => e.AccountId = account.Id);
        var row = RowId(await AssignTodayAsync(p.S, p.S.Raft, p.S.Harvest, employeeId), employeeId);
        await factory.UseDbAsync(db => db.Add(new WorkDayPlanMember
        {
            PlanId = p.PlanId, EmployeeId = employeeId, State = WorkDayMemberState.Accepted, InvitedAt = DateTimeOffset.UtcNow, RespondedAt = DateTimeOffset.UtcNow, WorkAssignmentId = row,
        }));
        await factory.UpdateAsync<WorkAssignment>(row, a => a.WorkDayPlanId = p.PlanId);
        var miniApp = await factory.LoginAsync(account.Username);
        var zaloId = "z" + Guid.NewGuid().ToString("N")[..12];
        await factory.UpdateAsync<Account>(account.Id, a => a.ZaloAccountId = zaloId);
        ZaloTokens.AddOrUpdate(miniApp, "fake:" + zaloId);
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");

        var scanned = await (await ScanAsync(miniApp, code)).BodyAsync(HttpStatusCode.OK);

        Assert.Equal("CheckIn", scanned.Str("action"));
        var record = await AttendanceOfAsync(employeeId);
        Assert.Equal((AttendanceMethod.PlanCode, (Guid?)account.Id), (record.CheckInMethod, record.CheckInRecordedByAccountId));
        // An account with no employee profile has nothing to record.
        Assert.Equal(HttpStatusCode.Forbidden, (await ScanAsync(p.S.Manager, code)).StatusCode);
    }

    [Fact]
    public async Task A_code_is_refused_until_a_session_is_opened_and_the_person_in_charge_extends_and_closes_it()
    {
        var p = await PlannedAsync();
        var noSession = await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}/attendance-code?action=CheckIn");
        Assert.Equal(HttpStatusCode.Conflict, noSession.StatusCode);
        Assert.Equal("NO_OPEN_SESSION", (await noSession.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());

        var opened = await p.S.Manager.PostAsJsonAsync($"{Plans}/{p.PlanId}/attendance-sessions", new { action = "CheckIn", browserLocation = new { lat = Lat, lng = Lng, accuracy = 10 } });
        var body = await opened.BodyAsync(HttpStatusCode.Created);
        var session = body.GetProperty("session");
        var sessionId = session.GetProperty("id").GetGuid();
        Assert.Equal(("CheckIn", "Browser", 150, true), (session.Str("action"), session.Str("locationSource"), session.GetProperty("radiusMeters").GetInt32(), session.GetProperty("isOpen").GetBoolean()));
        Assert.Equal(sessionId, body.GetProperty("code").GetProperty("sessionId").GetGuid());
        var twice = await p.S.Manager.PostAsJsonAsync($"{Plans}/{p.PlanId}/attendance-sessions", new { action = "CheckIn", browserLocation = new { lat = Lat, lng = Lng, accuracy = 10 } });
        Assert.Equal("SESSION_ALREADY_OPEN", (await twice.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());
        Assert.Equal(["Location token"], await Fields(await p.S.Manager.PostAsJsonAsync($"{Plans}/{p.PlanId}/attendance-sessions", new { action = "CheckOut", zaloAccessToken = "fake:x", locationToken = "nonsense" })));
        var noPosition = await p.S.Manager.PostAsJsonAsync($"{Plans}/{p.PlanId}/attendance-sessions", new { action = "CheckOut" });
        Assert.Equal("LOCATION_REQUIRED", (await noPosition.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());

        var live = await (await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}/attendance-sessions/current?action=CheckIn")).BodyAsync(HttpStatusCode.OK);
        Assert.Equal((0, 2), (live.GetProperty("scanned").GetArrayLength(), live.GetProperty("session").GetProperty("memberCount").GetInt32()));
        Assert.Equal(HttpStatusCode.NotFound, (await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}/attendance-sessions/current?action=CheckOut")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await ManagerAsync(factory, p.S.Zone)).PostAsync($"{Plans}/{p.PlanId}/attendance-sessions/{sessionId}/extend", null)).StatusCode);

        var extended = await (await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/attendance-sessions/{sessionId}/extend", null)).BodyAsync(HttpStatusCode.OK);
        Assert.True(extended.GetProperty("expiresAt").GetDateTimeOffset() > session.GetProperty("expiresAt").GetDateTimeOffset());
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");

        var closed = await (await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/attendance-sessions/{sessionId}/close", null)).BodyAsync(HttpStatusCode.OK);
        Assert.False(closed.GetProperty("isOpen").GetBoolean());
        var refused = await ScanAsync(p.MineClient, code);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("SESSION_CLOSED", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/attendance-sessions/{sessionId}/extend", null)).StatusCode);
        Assert.Equal("NO_OPEN_SESSION", (await (await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}/attendance-code?action=CheckIn")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task A_scan_too_far_is_refused_and_kept_and_the_request_sent_from_it_keeps_the_scan_as_evidence_when_the_manager_approves()
    {
        var p = await PlannedAsync();
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");

        var far = await ScanAsync(p.MineClient, code, metersNorth: 820, deviceId: "mine");
        var error = await far.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Conflict, far.StatusCode);
        Assert.Equal(("MSG-GEN-09", "TOO_FAR"), (error.GetProperty("title").GetString(), error.GetProperty("reasonCode").GetString()));
        Assert.InRange(error.GetProperty("distanceMeters").GetInt32(), 819, 821);
        var draft = error.GetProperty("requestDraft");
        Assert.Equal(("MissedCheckIn", Day(Today()), p.PlanId, error.GetProperty("scanAttemptId").GetGuid()), (draft.Str("type"), draft.Str("day"), draft.GetProperty("planId").GetGuid(), draft.GetProperty("scanAttemptId").GetGuid()));
        Assert.Equal(0, await factory.QueryAsync(db => db.Attendances.CountAsync(a => a.EmployeeId == p.Mine && a.Date == Today())));
        var attempt = await factory.QueryAsync(db => db.Set<AttendanceScanAttempt>().AsNoTracking().SingleAsync(a => a.EmployeeId == p.Mine));
        Assert.Equal((AttendanceScanOutcome.Refused, "TOO_FAR"), (attempt.Outcome, attempt.ReasonCode));
        Assert.NotEqual("mine", attempt.DeviceHash);

        // The employee sends the request the draft describes; somebody else's refused scan, or one for the other action, is not taken.
        // The time of the request stays within 30 minutes of the scan (a time further away is not an answer to that scan).
        var drafted = TimeOnly.Parse(draft.Str("requestedTime")!);
        if (drafted >= new TimeOnly(0, 45))
        {
            Assert.Equal(["Scan attempt"], await Fields(await p.MineClient.PostAsJsonAsync($"{Me}/leave-requests", new
            {
                type = draft.Str("type"), day = draft.Str("day"), requestedTime = drafted.AddMinutes(-45).ToString("HH:mm"), reason = "Em quên", clientOperationId = Guid.NewGuid(), scanAttemptId = attempt.Id,
            })));
        }

        var own = new { type = draft.Str("type"), day = draft.Str("day"), requestedTime = draft.Str("requestedTime"), reason = "Em ở bãi nhưng sóng yếu", clientOperationId = Guid.NewGuid() };
        Assert.Equal(["Scan attempt"], await Fields(await p.MineClient.PostAsJsonAsync($"{Me}/leave-requests", new { own.type, own.day, own.requestedTime, own.reason, scanAttemptId = Guid.NewGuid() })));
        Assert.Equal(["Scan attempt"], await Fields(await p.MineClient.PostAsJsonAsync($"{Me}/leave-requests", new { type = "MissedCheckOut", own.day, own.requestedTime, own.reason, scanAttemptId = attempt.Id })));
        var sent = await (await p.MineClient.PostAsJsonAsync($"{Me}/leave-requests", new { own.type, own.day, own.requestedTime, own.reason, scanAttemptId = attempt.Id })).BodyAsync(HttpStatusCode.Created);
        Assert.Equal(attempt.Id, sent.GetProperty("scanAttemptId").GetGuid());
        // One request answers a scan: a second one for it is refused, the first is named.
        var second = await p.MineClient.PostAsJsonAsync($"{Me}/leave-requests", new { own.type, own.day, own.requestedTime, reason = "Gửi lại", clientOperationId = Guid.NewGuid(), scanAttemptId = attempt.Id });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(sent.GetProperty("id").GetGuid(), (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("existingId").GetGuid());

        var rows = await (await p.S.Owner.GetAsync("/api/attendance/requests")).BodyAsync(HttpStatusCode.OK);
        var row = rows.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == sent.GetProperty("id").GetGuid());
        Assert.Equal(("TOO_FAR", "Browser"), (row.GetProperty("scan").Str("reasonCode"), row.GetProperty("scan").Str("locationSource")));
        var approved = await p.S.Owner.PostAsJsonAsync($"{Workforce}/leave-requests/{sent.GetProperty("id").GetGuid()}/review", new { approved = true, rowVersion = sent.Str("rowVersion") });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(AttendanceMethod.Request, (await AttendanceOfAsync(p.Mine)).CheckInMethod);

        var sheet = await (await p.S.Owner.GetAsync($"/api/attendance/sheet?from={Day(Today())}&to={Day(Today())}")).BodyAsync(HttpStatusCode.OK);
        var card = sheet.GetProperty("employees").EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == p.Mine)
            .GetProperty("days").EnumerateArray().Single().GetProperty("cards").EnumerateArray().Single(c => c.GetProperty("planId").GetGuid() == p.PlanId);
        Assert.Equal(("Request", true), (card.Str("checkInMethod"), card.GetProperty("suspicious").GetBoolean()));
        Assert.Equal((false, "TOO_FAR", "Browser"), (card.GetProperty("checkInEvidence").GetProperty("accepted").GetBoolean(), card.GetProperty("checkInEvidence").Str("reasonCode"), card.GetProperty("checkInEvidence").Str("locationSource")));
        Assert.Equal("TOO_FAR", Assert.Single(card.GetProperty("refusedScans").EnumerateArray()).Str("reasonCode"));

        // The filter keeps the people with a suspicious card.
        var suspicious = await (await p.S.Owner.GetAsync($"/api/attendance/sheet?from={Day(Today())}&to={Day(Today())}&suspiciousOnly=true")).BodyAsync(HttpStatusCode.OK);
        var suspiciousIds = suspicious.GetProperty("employees").EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(p.Mine, suspiciousIds);
        Assert.DoesNotContain(p.Other, suspiciousIds);
    }

    [Fact]
    public async Task A_person_not_on_the_plan_is_kept_as_refused_and_a_time_recorded_by_hand_after_a_refusal_needs_a_reason()
    {
        var p = await PlannedAsync();
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");
        var (stranger, strangerClient) = await AddLinkedEmployeeAsync(p.S);

        Assert.Equal(["Plan member"], await Fields(await ScanAsync(strangerClient, code, 10)));
        Assert.Equal(1, await factory.QueryAsync(db => db.Set<AttendanceScanAttempt>().CountAsync(a => a.EmployeeId == stranger && a.ReasonCode == "NOT_MEMBER")));
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(p.MineClient, code, 700)).StatusCode);

        var without = await p.S.Manager.PostAsJsonAsync($"{Plans}/{p.PlanId}/members/{p.MineMember}/check-in", new { reason = " " });
        Assert.Equal(["Reason"], await Fields(without));
        Assert.Equal(0, await factory.QueryAsync(db => db.Attendances.CountAsync(a => a.EmployeeId == p.Mine && a.Date == Today())));
        var withReason = await p.S.Manager.PostAsJsonAsync($"{Plans}/{p.PlanId}/members/{p.MineMember}/check-in", new { reason = "Điện thoại hỏng" });
        var plan = await withReason.BodyAsync(HttpStatusCode.OK);
        var mine = plan.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("employeeId").GetGuid() == p.Mine);
        Assert.Equal(("Manual", true), (mine.Str("checkInMethod"), mine.GetProperty("suspicious").GetBoolean()));
        Assert.Equal("TOO_FAR", Assert.Single(mine.GetProperty("refusedScans").EnumerateArray()).Str("reasonCode"));
        Assert.Equal("Điện thoại hỏng", (await AttendanceOfAsync(p.Mine)).CheckInReason);
        // A person with no refused scan is still recorded by hand without a reason.
        Assert.Equal(HttpStatusCode.OK, (await p.S.Manager.PostAsync($"{Plans}/{p.PlanId}/members/{p.OtherMember}/check-in", null)).StatusCode);
    }

    [Fact]
    public async Task The_owner_reads_and_saves_the_location_rules_of_the_sessions()
    {
        var s = await SetupWorkAsync(factory);

        var read = await (await s.Owner.GetAsync("/api/attendance-location-settings")).BodyAsync(HttpStatusCode.OK);
        Assert.Equal((150, 50, 15, true), (read.GetProperty("radiusMeters").GetInt32(), read.GetProperty("gpsAllowanceMeters").GetInt32(), read.GetProperty("sessionMinutes").GetInt32(), read.GetProperty("requireLocation").GetBoolean()));
        Assert.Equal(["Radius"], await Fields(await s.Owner.PutAsJsonAsync("/api/attendance-location-settings", new { radiusMeters = 5, gpsAllowanceMeters = 50, sessionMinutes = 15, requireLocation = true, rowVersion = read.Str("rowVersion") })));
        Assert.Equal(["GPS allowance"], await Fields(await s.Owner.PutAsJsonAsync("/api/attendance-location-settings", new { radiusMeters = 150, gpsAllowanceMeters = 101, sessionMinutes = 15, requireLocation = true, rowVersion = read.Str("rowVersion") })));
        Assert.Equal(["Session minutes"], await Fields(await s.Owner.PutAsJsonAsync("/api/attendance-location-settings", new { radiusMeters = 150, gpsAllowanceMeters = 50, sessionMinutes = 240, requireLocation = true, rowVersion = read.Str("rowVersion") })));

        var saved = await (await s.Owner.PutAsJsonAsync("/api/attendance-location-settings", new { radiusMeters = 200, gpsAllowanceMeters = 80, sessionMinutes = 20, requireLocation = false, rowVersion = read.Str("rowVersion") })).BodyAsync(HttpStatusCode.OK);
        Assert.Equal((200, 80, 20, false), (saved.GetProperty("settings").GetProperty("radiusMeters").GetInt32(), saved.GetProperty("settings").GetProperty("gpsAllowanceMeters").GetInt32(), saved.GetProperty("settings").GetProperty("sessionMinutes").GetInt32(), saved.GetProperty("settings").GetProperty("requireLocation").GetBoolean()));
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Manager.GetAsync("/api/attendance-location-settings")).StatusCode);

        // Put the defaults back: other tests of the class share the cooperative.
        var back = await (await s.Owner.GetAsync("/api/attendance-location-settings")).BodyAsync(HttpStatusCode.OK);
        (await s.Owner.PutAsJsonAsync("/api/attendance-location-settings", new { radiusMeters = 150, gpsAllowanceMeters = 50, sessionMinutes = 15, requireLocation = true, rowVersion = back.Str("rowVersion") })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task An_employee_may_scan_ten_times_a_minute_and_the_next_scan_is_refused_with_too_many_requests()
    {
        var p = await PlannedAsync();

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await ScanAsync(p.MineClient, "not a code")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await ScanAsync(p.MineClient, "not a code")).StatusCode);
    }

    [Fact]
    public async Task A_seasonal_worker_links_zalo_by_the_phone_of_the_profile_then_scans_and_reads_their_own_work_with_no_grant()
    {
        var p = await PlannedAsync();
        var seasonal = await AddEmployeeAsync(p.S);
        var phone = await factory.QueryAsync(db => db.Employees.Where(e => e.Id == seasonal).Select(e => e.PhoneNumber!).SingleAsync());
        var row = RowId(await AssignTodayAsync(p.S, p.S.Raft, p.S.Harvest, seasonal), seasonal);
        await factory.UseDbAsync(db => db.Add(new WorkDayPlanMember
        {
            PlanId = p.PlanId, EmployeeId = seasonal, State = WorkDayMemberState.Accepted, InvitedAt = DateTimeOffset.UtcNow, RespondedAt = DateTimeOffset.UtcNow, WorkAssignmentId = row,
        }));
        await factory.UpdateAsync<WorkAssignment>(row, a => a.WorkDayPlanId = p.PlanId);

        // The Mini App, opened for the first time: no account yet, only the phone number on the profile.
        var zaloToken = "fake:z" + Guid.NewGuid().ToString("N")[..12];
        var client = factory.CreateClient();
        var linked = await (await client.PostAsJsonAsync("/api/auth/zalo/link", new { zaloAccessToken = zaloToken, phoneToken = "fake:" + phone, clientType = "Mobile", deviceName = "test" })).BodyAsync(HttpStatusCode.OK);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", linked.Str("accessToken"));
        ZaloTokens.AddOrUpdate(client, zaloToken);
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");

        var scanned = await (await ScanAsync(client, code)).BodyAsync(HttpStatusCode.OK);

        Assert.Equal("CheckIn", scanned.Str("action"));
        Assert.Equal(AttendanceMethod.PlanCode, (await AttendanceOfAsync(seasonal)).CheckInMethod);
        var work = await (await client.GetAsync($"{Me}/workforce?from={Day(Today())}&to={Day(Today())}")).BodyAsync(HttpStatusCode.OK);
        Assert.Equal(seasonal, work.GetProperty("employeeId").GetGuid());
        Assert.Equal(1, work.GetProperty("attendance").GetArrayLength());
        Assert.False(await factory.QueryAsync(db => db.AccessGrants.AnyAsync(g => g.Account.ZaloAccountId == zaloToken.Substring(5))));
    }

    [Fact]
    public async Task An_employee_whose_account_is_not_linked_to_zalo_gets_location_required_with_a_request_to_send()
    {
        var p = await PlannedAsync();
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");
        var (unlinked, unlinkedClient) = await AddLinkedEmployeeAsync(p.S);
        var rows = await AssignTodayAsync(p.S, p.S.Raft, p.S.Harvest, unlinked);
        await factory.UseDbAsync(db => db.Add(new WorkDayPlanMember
        {
            PlanId = p.PlanId, EmployeeId = unlinked, State = WorkDayMemberState.Accepted, InvitedAt = DateTimeOffset.UtcNow, RespondedAt = DateTimeOffset.UtcNow, WorkAssignmentId = RowId(rows, unlinked),
        }));
        await factory.UpdateAsync<WorkAssignment>(RowId(rows, unlinked), a => a.WorkDayPlanId = p.PlanId);

        var refused = await ScanAsync(unlinkedClient, code, 5);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("LOCATION_REQUIRED", body.GetProperty("reasonCode").GetString());
        Assert.Equal("MissedCheckIn", body.GetProperty("requestDraft").Str("type"));
        Assert.Equal(0, await factory.QueryAsync(db => db.Attendances.CountAsync(a => a.EmployeeId == unlinked && a.Date == Today())));
    }

    [Fact]
    public async Task The_clean_up_clears_the_coordinates_of_old_sessions_and_scans_and_keeps_the_distance()
    {
        var p = await PlannedAsync();
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");
        Assert.Equal(HttpStatusCode.OK, (await ScanAsync(p.MineClient, code, 60)).StatusCode);
        var attempt = await factory.QueryAsync(db => db.Set<AttendanceScanAttempt>().AsNoTracking().SingleAsync(a => a.EmployeeId == p.Mine));
        Assert.NotNull(attempt.Latitude);
        var job = factory.Services.GetRequiredService<AttendanceCoordinateCleanupJob>();

        // Recent: nothing is cleared.
        await job.RunOnceAsync(DateTimeOffset.UtcNow);
        Assert.NotNull((await factory.QueryAsync(db => db.Set<AttendanceScanAttempt>().AsNoTracking().SingleAsync(a => a.Id == attempt.Id))).Latitude);

        // A hundred days on: the coordinates of the scan and of the session are gone, the distance stays.
        await job.RunOnceAsync(DateTimeOffset.UtcNow.AddDays(100));

        var cleared = await factory.QueryAsync(db => db.Set<AttendanceScanAttempt>().AsNoTracking().SingleAsync(a => a.Id == attempt.Id));
        Assert.Equal((null, null, attempt.DistanceMeters), (cleared.Latitude, cleared.Longitude, cleared.DistanceMeters));
        var session = await factory.QueryAsync(db => db.Set<AttendanceSession>().AsNoTracking().SingleAsync(x => x.Id == attempt.SessionId));
        Assert.Equal((null, null), (session.OriginLatitude, session.OriginLongitude));
    }

    [Fact]
    public async Task A_scan_without_a_position_is_location_required_with_a_request_to_send_and_the_mini_app_account_sends_it()
    {
        var p = await PlannedAsync();
        var employeeId = await AddEmployeeAsync(p.S);
        var account = await factory.AddAccountAsync(NewCode(), Password, SubjectType.Staff);
        await factory.GrantAsync(account, StaffRole.Employee, p.S.Zone);
        await factory.UpdateAsync<Employee>(employeeId, e => e.AccountId = account.Id);
        var row = RowId(await AssignTodayAsync(p.S, p.S.Raft, p.S.Harvest, employeeId), employeeId);
        await factory.UseDbAsync(db => db.Add(new WorkDayPlanMember
        {
            PlanId = p.PlanId, EmployeeId = employeeId, State = WorkDayMemberState.Accepted, InvitedAt = DateTimeOffset.UtcNow, RespondedAt = DateTimeOffset.UtcNow, WorkAssignmentId = row,
        }));
        await factory.UpdateAsync<WorkAssignment>(row, a => a.WorkDayPlanId = p.PlanId);
        var miniApp = await factory.LoginAsync(account.Username);
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");

        // The phone could not give a position: no Zalo tokens at all. Not a field error: a refusal that is kept and offers the request.
        var refused = await miniApp.PostAsJsonAsync($"{Plans}/attendance-scans", new { code, deviceId = "phone-without-location" });
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(("MSG-GEN-09", "LOCATION_REQUIRED"), (body.GetProperty("title").GetString(), body.GetProperty("reasonCode").GetString()));
        Assert.False(body.TryGetProperty("distanceMeters", out _));
        var draft = body.GetProperty("requestDraft");
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("distanceMeters").ValueKind);
        Assert.Equal(body.GetProperty("scanAttemptId").GetGuid(), draft.GetProperty("scanAttemptId").GetGuid());
        var attempt = await factory.QueryAsync(db => db.Set<AttendanceScanAttempt>().AsNoTracking().SingleAsync(a => a.EmployeeId == employeeId));
        Assert.Equal(("LOCATION_REQUIRED", (int?)null), (attempt.ReasonCode, attempt.DistanceMeters));

        // The account of the Mini App sends the request.
        var request = new { type = draft.Str("type"), day = draft.Str("day"), requestedTime = draft.Str("requestedTime"), reason = "Điện thoại không bắt được định vị", clientOperationId = Guid.NewGuid(), scanAttemptId = attempt.Id };
        var sent = await (await miniApp.PostAsJsonAsync($"{Plans}/attendance-requests", request)).BodyAsync(HttpStatusCode.Created);
        Assert.Equal((attempt.Id, employeeId), (sent.GetProperty("scanAttemptId").GetGuid(), sent.GetProperty("employeeId").GetGuid()));
        // An account with no employee profile has nobody to send for.
        Assert.Equal(HttpStatusCode.Forbidden, (await p.S.Manager.PostAsJsonAsync($"{Plans}/attendance-requests", request)).StatusCode);
    }
}
