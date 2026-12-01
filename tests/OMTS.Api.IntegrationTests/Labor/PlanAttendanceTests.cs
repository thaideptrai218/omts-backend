using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Infrastructure;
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

    private static async Task<JsonElement> CodeAsync(HttpClient client, Guid planId, string action) =>
        await (await client.GetAsync($"{Plans}/{planId}/attendance-code?action={action}")).BodyAsync(HttpStatusCode.OK);

    private static Task<List<string>> Fields(HttpResponseMessage response) => Sales.PurchaseRequestTestKit.InvalidFieldsAsync(response);

    private static Task<HttpResponseMessage> ScanAsync(HttpClient employee, string? code) => employee.PostAsJsonAsync($"{Me}/attendance-scans", new { code });

    private Task<Attendance> AttendanceOfAsync(Guid employeeId) => factory.QueryAsync(db => db.Attendances.AsNoTracking().SingleAsync(a => a.EmployeeId == employeeId && a.Date == Today()));

    [Fact]
    public async Task The_person_in_charge_shows_a_check_in_code_then_a_check_out_code_and_the_people_of_the_plan_scan_them()
    {
        var p = await PlannedAsync();

        var checkIn = await CodeAsync(p.S.Manager, p.PlanId, "CheckIn");
        Assert.Equal(("CheckIn", 30), (checkIn.Str("action"), checkIn.GetProperty("lifetimeSeconds").GetInt32()));
        var scanned = await (await ScanAsync(p.MineClient, checkIn.Str("code"))).BodyAsync(HttpStatusCode.OK);

        Assert.Equal(("CheckIn", p.PlanId), (scanned.Str("action"), scanned.GetProperty("planId").GetGuid()));
        var record = await AttendanceOfAsync(p.Mine);
        Assert.Equal((AttendanceMethod.PlanCode, (Guid?)null), (record.CheckInMethod, record.CheckInRecordedByAccountId));
        // The same code again does not record a second check-in.
        Assert.Equal(HttpStatusCode.Conflict, (await ScanAsync(p.MineClient, checkIn.Str("code"))).StatusCode);

        var plan = await (await p.S.Manager.GetAsync($"{Plans}/{p.PlanId}")).BodyAsync(HttpStatusCode.OK);
        Assert.Equal("InProgress", plan.Str("status"));
        Assert.True(plan.GetProperty("allowed").GetProperty("canTakeAttendance").GetBoolean());
        var mine = plan.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("employeeId").GetGuid() == p.Mine);
        Assert.NotEqual(JsonValueKind.Null, mine.GetProperty("checkInAt").ValueKind);
        Assert.Equal("PlanCode", mine.Str("checkInMethod"));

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
        // The employee app token does not show codes, nor does an account token scan them.
        Assert.Equal(HttpStatusCode.Unauthorized, (await p.MineClient.GetAsync($"{Plans}/{p.PlanId}/attendance-code?action=CheckIn")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ScanAsync(p.S.Manager, "OMTS-PLAN")).StatusCode);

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
        var code = (await CodeAsync(p.S.Manager, p.PlanId, "CheckIn")).Str("code");

        var scanned = await (await miniApp.PostAsJsonAsync($"{Plans}/attendance-scans", new { code })).BodyAsync(HttpStatusCode.OK);

        Assert.Equal("CheckIn", scanned.Str("action"));
        var record = await AttendanceOfAsync(employeeId);
        Assert.Equal((AttendanceMethod.PlanCode, (Guid?)account.Id), (record.CheckInMethod, record.CheckInRecordedByAccountId));
        // An account with no employee profile has nothing to record.
        Assert.Equal(HttpStatusCode.Forbidden, (await p.S.Manager.PostAsJsonAsync($"{Plans}/attendance-scans", new { code })).StatusCode);
    }
}
