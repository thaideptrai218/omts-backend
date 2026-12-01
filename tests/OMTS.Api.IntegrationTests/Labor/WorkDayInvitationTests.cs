using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Employees.EmployeeRequests;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;
using static OMTS.Api.IntegrationTests.Labor.WorkTestKit;

namespace OMTS.Api.IntegrationTests.Labor;

/// <summary>
/// Lời mời làm việc (owner decision of 30/11/2026): an employee whose account is linked to the profile reads the invitations of the work-day plans and accepts or declines them from the Mini App, with
/// the account token. Nobody answers for another employee.
/// </summary>
public class WorkDayInvitationTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string Invitations = "/api/me/work-day-invitations";

    private sealed record Invited(WorkSetup S, HttpClient MiniApp, Guid PlanId);

    // A plan of tomorrow on the raft, in charge of the Zone Manager, short of people, with the employee of the Mini App account invited.
    private async Task<Invited> InvitedAsync()
    {
        var s = await SetupWorkAsync(factory);
        var employeeId = await AddEmployeeAsync(s);
        var account = await factory.AddAccountAsync(NewCode(), Password, SubjectType.Staff);
        await factory.GrantAsync(account, StaffRole.Employee, s.Zone);
        await factory.UpdateAsync<Employee>(employeeId, e => e.AccountId = account.Id);
        var managerId = (await (await s.Manager.GetAsync("/api/me")).BodyAsync(HttpStatusCode.OK)).GetProperty("accountId").GetGuid();
        var plan = new WorkDayPlan
        {
            Code = "KNL" + NewCode()[..8], Kind = WorkDayPlanKind.Seeding, Status = WorkDayPlanStatus.Staffing, WorkDate = Today().AddDays(1), ZoneId = s.Zone.Id, RaftId = s.Raft.Id,
            JobTypeId = s.Hanging, CreatorAccountId = managerId, ResponsibleAccountId = managerId, RequiredPeople = 2, ClientOperationId = Guid.NewGuid(),
        };
        var member = new WorkDayPlanMember
        {
            Plan = plan, EmployeeId = employeeId, State = WorkDayMemberState.Invited, InvitedAt = DateTimeOffset.UtcNow, Deadline = DateTimeOffset.UtcNow.AddMinutes(30),
        };
        await factory.UseDbAsync(db => db.AddRange(plan, member));
        return new Invited(s, await factory.LoginAsync(account.Username), plan.Id);
    }

    private static Task<HttpResponseMessage> AnswerAsync(HttpClient client, Guid planId, bool accept, string? reason = null) =>
        client.PostAsJsonAsync($"{Invitations}/{planId}/response", new { accept, reason });

    [Fact]
    public async Task The_invited_employee_reads_the_invitation_and_accepts_it_from_the_mini_app()
    {
        var i = await InvitedAsync();

        var row = (await (await i.MiniApp.GetAsync(Invitations)).BodyAsync(HttpStatusCode.OK)).EnumerateArray().Single();
        Assert.Equal((i.PlanId, "Invited", true), (row.GetProperty("planId").GetGuid(), row.Str("state"), row.GetProperty("canAnswer").GetBoolean()));

        var answered = await (await AnswerAsync(i.MiniApp, i.PlanId, true)).BodyAsync(HttpStatusCode.OK);

        Assert.Equal(("Accepted", false), (answered.Str("state"), answered.GetProperty("canAnswer").GetBoolean()));
        var plan = await (await i.S.Manager.GetAsync($"/api/work-day-plans/{i.PlanId}")).BodyAsync(HttpStatusCode.OK);
        var member = plan.GetProperty("members").EnumerateArray().Single();
        Assert.Equal("Accepted", member.Str("state"));
        Assert.NotEqual(JsonValueKind.Null, member.GetProperty("assignmentId").ValueKind);
    }

    [Fact]
    public async Task Declining_keeps_the_reason_and_only_the_invited_employee_answers()
    {
        var i = await InvitedAsync();
        var stranger = await factory.AddAccountAsync(NewCode(), Password, SubjectType.Staff);
        await factory.GrantAsync(stranger, StaffRole.Employee, i.S.Zone);

        Assert.Equal(HttpStatusCode.Forbidden, (await AnswerAsync(await factory.LoginAsync(stranger.Username), i.PlanId, true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await i.S.Manager.GetAsync(Invitations)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync(Invitations)).StatusCode);

        var declined = await (await AnswerAsync(i.MiniApp, i.PlanId, false, "Bận việc nhà")).BodyAsync(HttpStatusCode.OK);

        Assert.Equal(("Declined", "Bận việc nhà"), (declined.Str("state"), declined.Str("reason")));

        // A person who declined may change to yes while the plan has room and the deadline has not passed.
        var changed = await (await AnswerAsync(i.MiniApp, i.PlanId, true)).BodyAsync(HttpStatusCode.OK);
        Assert.Equal("Accepted", changed.Str("state"));
        // ... but not back to no: the person in charge takes them off.
        Assert.Equal(HttpStatusCode.Conflict, (await AnswerAsync(i.MiniApp, i.PlanId, false)).StatusCode);
    }

    [Fact]
    public async Task A_locked_plan_ends_the_waiting_invitations_and_a_late_accept_is_unsuccessful_not_an_error()
    {
        var i = await InvitedAsync();

        var locked = await (await i.S.Manager.PostAsJsonAsync($"/api/work-day-plans/{i.PlanId}/lock", new { confirmShort = true })).BodyAsync(HttpStatusCode.OK);

        Assert.Equal("Locked", locked.Str("status"));
        Assert.Equal("Unsuccessful", locked.GetProperty("members").EnumerateArray().Single().Str("state"));
        var late = await (await AnswerAsync(i.MiniApp, i.PlanId, true)).BodyAsync(HttpStatusCode.OK);
        Assert.Equal("Unsuccessful", late.Str("state"));
    }

    [Fact]
    public async Task Locking_a_short_plan_asks_first_and_the_attendance_code_opens_once_it_is_locked()
    {
        var i = await InvitedAsync();
        var plan = $"/api/work-day-plans/{i.PlanId}";

        var question = await i.S.Manager.PostAsJsonAsync($"{plan}/lock", new { });
        Assert.Equal(HttpStatusCode.Conflict, question.StatusCode);
        Assert.Equal("CONFIRM_SHORT", (await question.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reasonCode").GetString());
        Assert.Equal(HttpStatusCode.OK, (await i.S.Manager.PostAsJsonAsync($"{plan}/lock", new { confirmShort = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await i.S.Manager.PostAsJsonAsync($"{plan}/invite", new { employeeIds = new[] { Guid.NewGuid() } })).StatusCode);

        var opened = await (await i.S.Manager.PostAsJsonAsync($"{plan}/unlock", new { })).BodyAsync(HttpStatusCode.OK);
        Assert.Equal("Staffing", opened.Str("status"));
    }
}
