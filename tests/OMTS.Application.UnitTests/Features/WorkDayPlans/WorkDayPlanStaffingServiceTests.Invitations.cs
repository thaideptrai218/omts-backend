using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// The answer of an invited employee under the rules of 01/12/2026 (a conflicting answer is read again, the loser of the last place gets "Không thành công", a person may change a no to a yes, several plans a day when
/// the times do not overlap), the lock of the team ("Đã chốt"), the ZNS message of an invitation and the notices of a plan that changes.
/// </summary>
public sealed partial class WorkDayPlanStaffingServiceTests
{
    private static DateTimeOffset At(int hour, int minute = 0) => new(Tomorrow.Year, Tomorrow.Month, Tomorrow.Day, hour, minute, 0, TimeSpan.FromHours(7));

    private static WorkDayPlan OtherPlan(Fixture f, string code, DateTimeOffset start, DateTimeOffset end) => new()
    {
        Code = code, Kind = WorkDayPlanKind.Seeding, WorkDate = Tomorrow, StartsAt = start, ExpectedEndAt = end, ZoneId = f.Zone.Id, Zone = f.Zone, RaftId = f.OtherRaft.Id, Raft = f.OtherRaft,
        Status = WorkDayPlanStatus.Ready, RequiredPeople = 1,
    };

    /// <summary>An assignment of the person on another plan of the day, as the database would hold it.</summary>
    private static WorkAssignment OnOtherPlan(Fixture f, Employee employee, WorkDayPlan other, DateTimeOffset? startsAt = null)
    {
        var row = new WorkAssignment
        {
            EmployeeId = employee.Id, Date = Tomorrow, RaftId = f.OtherRaft.Id, ZoneId = f.Zone.Id, JobTypeId = f.Job.Id, WorkDayPlanId = other.Id, WorkDayPlan = other, StartsAt = startsAt,
        };
        f.Store.Add(row);
        row.WorkDayPlan = other;
        return row;
    }

    /// <summary>What a save that failed leaves behind in the database: nothing of the attempt.</summary>
    private static void Forget(Fixture f, WorkDayPlanMember member)
    {
        member.State = WorkDayMemberState.Invited;
        member.WorkAssignmentId = null;
        member.RespondedAt = null;
        f.Store.Rows.Clear();
    }

    // ---- Answering: retries and the last place ----

    [Fact]
    public async Task A_save_that_meets_another_answer_is_read_again_and_the_loser_of_the_last_place_gets_unsuccessful()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        f.Minh.AccountId = Guid.NewGuid();
        var minh = f.Invited(f.Minh);
        f.SaveFailures.Enqueue(new ConcurrencyConflictException(new InvalidOperationException()));
        f.OnDiscard = () =>
        {
            // What the database holds after the other answer: Minh took the last place, Lan's tentative answer is gone.
            lan.State = WorkDayMemberState.Invited;
            lan.WorkAssignmentId = null;
            f.Store.Rows.Clear();
            minh.State = WorkDayMemberState.Accepted;
            f.Plan.Status = WorkDayPlanStatus.Ready;
        };

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(WorkDayMemberState.Unsuccessful, result.Value!.State);
        Assert.Equal(WorkDayMemberState.Unsuccessful, lan.State);
        Assert.Empty(f.Store.Rows);
        Assert.Equal(1, f.Discards);
    }

    [Fact]
    public async Task A_conflict_that_keeps_happening_ends_after_three_attempts_with_the_conflict()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        f.OnDiscard = () => Forget(f, lan);
        for (var i = 0; i < 3; i++)
        {
            f.SaveFailures.Enqueue(new ConcurrencyConflictException(new InvalidOperationException()));
        }

        var services = Build(f, Worker(f.Lan));

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default));
        Assert.Equal(2, f.Discards);
    }

    [Fact]
    public async Task A_unique_assignment_taken_meanwhile_is_busy_elsewhere_and_not_a_server_error()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        f.OnDiscard = () => Forget(f, lan);
        for (var i = 0; i < 3; i++)
        {
            f.SaveFailures.Enqueue(new DuplicateRecordException(new InvalidOperationException()));
        }

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal((ErrorKind.Conflict, "BUSY_ELSEWHERE"), (result.Error!.Kind, result.Error.Details!["reasonCode"]));
    }

    [Theory]
    [InlineData(WorkDayMemberState.Unsuccessful)]
    [InlineData(WorkDayMemberState.ConfirmedOnBehalf)]
    public async Task The_same_answer_after_the_invitation_ended_or_was_confirmed_for_returns_the_stored_state(WorkDayMemberState stored)
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        lan.State = stored;
        var services = Build(f, Worker(f.Lan));

        var accepted = await services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var declined = await services.Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(false, null), default);

        Assert.True(accepted.IsSuccess);
        Assert.Equal(stored, accepted.Value!.State);
        // A no to a place that is confirmed for the person is refused; to one that ended it shows what is stored.
        Assert.Equal(stored == WorkDayMemberState.Unsuccessful, declined.IsSuccess);
        Assert.Equal(0, f.Saves);
    }

    [Fact]
    public async Task An_accept_after_the_invitation_expired_is_unsuccessful_and_not_an_error()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan, Now.AddMinutes(-5));
        lan.State = WorkDayMemberState.Expired;

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal((WorkDayMemberState.Unsuccessful, WorkDayMemberState.Unsuccessful), (lan.State, result.Value!.State));
        Assert.Empty(f.Store.Rows);
    }

    [Fact]
    public async Task A_person_who_declined_may_accept_before_the_deadline_while_the_plan_has_room()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        var services = Build(f, Worker(f.Lan));
        await services.Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(false, "Bận"), default);
        Assert.Equal(WorkDayMemberState.Declined, lan.State);
        Assert.True(Assert.Single((await services.Staffing.MyInvitationsAsync(default)).Value!).CanAnswer);

        var changed = await services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal(WorkDayMemberState.Accepted, changed.Value!.State);
        Assert.Null(lan.Reason);
        Assert.Equal(f.Plan.Id, Assert.Single(f.Store.Rows).WorkDayPlanId);
    }

    [Fact]
    public async Task A_person_who_declined_and_accepts_after_the_plan_filled_is_unsuccessful()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        lan.State = WorkDayMemberState.Declined;
        f.Invited(f.Minh).State = WorkDayMemberState.Accepted;

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal(WorkDayMemberState.Unsuccessful, result.Value!.State);
    }

    [Fact]
    public async Task A_no_to_a_place_already_accepted_is_refused_and_a_missing_answer_names_the_accept_field()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        lan.State = WorkDayMemberState.Accepted;
        var services = Build(f, Worker(f.Lan));

        var no = await services.Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(false, null), default);
        var none = await services.Staffing.AnswerAsync(f.Plan.Id, new AnswerWorkDayInvitationRequest(null, null), default);

        Assert.Equal("NOT_PENDING", no.Error!.Details!["reasonCode"]);
        Assert.Equal("Accept", none.Error!.Details!["field"]);
    }

    [Fact]
    public async Task An_employee_who_left_cannot_answer_or_list_invitations()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan);
        f.Lan.StatusId = StatusIds.Employee.Left;
        var services = Build(f, Worker(f.Lan));

        var answer = await services.Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var list = await services.Staffing.MyInvitationsAsync(default);

        Assert.Equal((ErrorKind.Forbidden, ErrorKind.Forbidden), (answer.Error!.Kind, list.Error!.Kind));
    }

    [Fact]
    public async Task A_refusal_made_for_the_person_in_charge_reaches_the_employee_as_a_vietnamese_sentence_with_the_plan_code()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        f.Store.Attendance.Add(new Attendance { EmployeeId = f.Lan.Id, Date = Tomorrow, CheckInAt = At(6) });

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.Equal((ErrorKind.Conflict, MessageCodes.Gen09, "CANNOT_ACCEPT"), (result.Error!.Kind, result.Error.Message.Code, result.Error.Details!["reasonCode"]));
        Assert.Contains("Hãy báo người phụ trách kế hoạch KNL000001", result.Error.Message.Text);
        Assert.DoesNotContain("checked in", result.Error.Message.Text);
        Assert.Equal(WorkDayMemberState.Invited, lan.State);
    }

    // ---- Several plans a day ----

    [Fact]
    public async Task Another_plan_the_same_day_at_an_overlapping_time_is_busy_elsewhere_for_the_employee_and_the_person_in_charge()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(8);
        f.Plan.ExpectedEndAt = At(12);
        var lan = f.Invited(f.Lan);
        var other = OtherPlan(f, "KNL000002", At(10), At(14));
        var row = OnOtherPlan(f, f.Lan, other);

        var answered = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);
        var confirmed = await Build(f, Owner()).Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(move: true), default);

        Assert.Equal("BUSY_ELSEWHERE", answered.Error!.Details!["reasonCode"]);
        Assert.Contains("KNL000002", answered.Error.Message.Text);
        Assert.Contains("Bạn", answered.Error.Message.Text);
        Assert.Equal("BUSY_ELSEWHERE", confirmed.Error!.Details!["reasonCode"]);
        Assert.Contains("Lan", confirmed.Error.Message.Text);
        Assert.Equal(WorkDayMemberState.Invited, lan.State);
        Assert.Same(row, Assert.Single(f.Store.Rows));
    }

    [Fact]
    public async Task A_second_plan_at_another_time_gets_its_own_assignment_and_the_first_stays()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(14);
        f.Plan.ExpectedEndAt = At(17);
        var lan = f.Invited(f.Lan);
        var morning = OtherPlan(f, "KNL000002", At(6), At(10));
        var first = OnOtherPlan(f, f.Lan, morning);

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, f.Store.Rows.Count);
        Assert.Null(first.StartsAt);
        Assert.Equal(morning.Id, first.WorkDayPlanId);
        var second = f.Store.Rows.Single(r => r.WorkDayPlanId == f.Plan.Id);
        Assert.Equal(At(14), second.StartsAt);
        Assert.Equal((WorkDayMemberState.Accepted, second.Id), (lan.State, lan.WorkAssignmentId));
        Assert.Equal(1, f.Saves);
    }

    [Fact]
    public async Task A_confirmation_on_behalf_follows_the_same_rule_and_does_not_take_the_person_off_the_other_plan()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(14);
        f.Plan.ExpectedEndAt = At(17);
        var lan = f.Invited(f.Lan);
        var morning = OtherPlan(f, "KNL000002", At(6), At(10));
        OnOtherPlan(f, f.Lan, morning);

        var result = await Build(f, Owner()).Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, f.Store.Rows.Count);
        Assert.DoesNotContain(f.Audit.Added, e => e.Action == "WorkDayPlan.MemberRemoved");
    }

    [Fact]
    public async Task A_plan_that_starts_before_the_first_one_takes_the_place_without_a_start_time_after_the_first_moves_to_its_own()
    {
        var f = new Fixture(required: 2);
        f.Plan.StartsAt = At(5);
        f.Plan.ExpectedEndAt = At(8);
        var lan = f.Invited(f.Lan);
        var later = OtherPlan(f, "KNL000002", At(14), At(17));
        var first = OnOtherPlan(f, f.Lan, later);

        var result = await Build(f, Worker(f.Lan)).Staffing.AnswerAsync(f.Plan.Id, Accept(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(At(14), first.StartsAt);
        Assert.Null(f.Store.Rows.Single(r => r.WorkDayPlanId == f.Plan.Id).StartsAt);
        // The old first assignment is moved and saved before the new one is added: two saves.
        Assert.Equal(2, f.Saves);
    }

    // ---- Locking the team ----

    [Fact]
    public async Task Locking_a_plan_that_is_short_asks_first_and_locks_with_the_confirmation()
    {
        var f = new Fixture(required: 3);
        var confirmed = f.Invited(f.Lan);
        confirmed.State = WorkDayMemberState.Accepted;
        var waiting = f.Invited(f.Minh);
        f.Minh.AccountId = Guid.NewGuid();
        f.Lan.AccountId = Guid.NewGuid();
        var manager = Manager(f.Zone.Id);
        f.Plan.ResponsibleAccountId = manager.AccountId;
        var services = Build(f, manager);

        var question = await services.Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(), default);

        Assert.Equal((ErrorKind.Conflict, "CONFIRM_SHORT", 2), (question.Error!.Kind, question.Error.Details!["reasonCode"], question.Error.Details["missing"]));
        Assert.Equal(WorkDayPlanStatus.Staffing, f.Plan.Status);

        var locked = await services.Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(ConfirmShort: true), default);

        Assert.True(locked.IsSuccess);
        Assert.Equal(WorkDayPlanStatus.Locked, f.Plan.Status);
        Assert.Equal(WorkDayMemberState.Unsuccessful, waiting.State);
        Assert.Contains(NotificationTypes.WorkDayPlanUnsuccessful, f.NoticeTypes);
        Assert.Contains(f.Notices, n => n == "Lịch đã chốt");
        Assert.Contains(f.Audit.Added, e => e.Action == "WorkDayPlan.StatusChanged");
        Assert.Equal("Thiếu 2 người", locked.Value!.Staffing.Warning);
    }

    [Fact]
    public async Task A_full_plan_is_locked_without_a_question_and_a_locked_plan_takes_no_more_invitations_or_confirmations()
    {
        var f = new Fixture(required: 1);
        var lan = f.Invited(f.Lan);
        f.Invited(f.Minh);
        var services = Build(f, Owner());
        await services.Staffing.ConfirmAsync(f.Plan.Id, lan.Id, Confirm(), default);
        Assert.Equal(WorkDayPlanStatus.Ready, f.Plan.Status);

        var locked = await services.Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(), default);
        var invite = await services.Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Nam.Id], null), default);
        var confirmEmployee = await services.Staffing.ConfirmEmployeeAsync(f.Plan.Id, new ConfirmWorkDayEmployeeRequest(f.Nam.Id, "Gọi điện"), default);

        Assert.Equal(WorkDayPlanStatus.Locked, locked.Value!.Status);
        Assert.Equal(("PLAN_LOCKED", "PLAN_LOCKED"), (invite.Error!.Details!["reasonCode"], confirmEmployee.Error!.Details!["reasonCode"]));
        Assert.True(locked.Value.Allowed.CanUnlock);
        Assert.False(locked.Value.Allowed.CanLock);
    }

    [Fact]
    public async Task Opening_a_locked_plan_again_gives_back_ready_or_staffing_and_tells_the_team()
    {
        var f = new Fixture(required: 2);
        var lan = f.Invited(f.Lan);
        lan.State = WorkDayMemberState.Accepted;
        f.Lan.AccountId = Guid.NewGuid();
        f.Plan.Status = WorkDayPlanStatus.Locked;
        var services = Build(f, Owner());

        var opened = await services.Staffing.UnlockAsync(f.Plan.Id, new UnlockWorkDayPlanRequest(), default);

        Assert.Equal(WorkDayPlanStatus.Staffing, opened.Value!.Status);
        Assert.Contains(f.Notices, n => n == "Lịch được mở lại");

        var again = await services.Staffing.UnlockAsync(f.Plan.Id, new UnlockWorkDayPlanRequest(), default);
        Assert.Equal(WorkDayPlanGateRules.PlanNotLocked, again.Error!.Details!["reasonCode"]);
    }

    [Fact]
    public async Task Only_the_person_in_charge_or_the_owner_locks_the_plan()
    {
        var f = new Fixture(required: 1);
        f.Invited(f.Lan).State = WorkDayMemberState.Accepted;
        f.Plan.Status = WorkDayPlanStatus.Ready;
        var otherManager = Manager(f.Zone.Id);

        var denied = await Build(f, otherManager).Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(), default);
        var owner = await Build(f, Owner()).Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(), default);

        Assert.Equal(ErrorKind.Forbidden, denied.Error!.Kind);
        Assert.True(owner.IsSuccess);
    }

    [Fact]
    public async Task A_plan_that_started_cannot_be_locked_and_a_locked_plan_stays_locked_when_people_change()
    {
        var f = new Fixture(required: 1);
        f.Plan.Status = WorkDayPlanStatus.InProgress;
        var services = Build(f, Owner());

        var started = await services.Staffing.LockAsync(f.Plan.Id, new LockWorkDayPlanRequest(true), default);

        Assert.Equal("PLAN_STARTED", started.Error!.Details!["reasonCode"]);

        var lan = f.Invited(f.Lan);
        lan.State = WorkDayMemberState.Accepted;
        f.Plan.Status = WorkDayPlanStatus.Locked;
        var removed = await services.Staffing.RemoveMemberAsync(f.Plan.Id, lan.Id, null, default);
        Assert.Equal(WorkDayPlanStatus.Locked, removed.Value!.Status);
        Assert.Equal("Thiếu 1 người", removed.Value.Staffing.Warning);
    }

    // ---- ZNS and notices ----

    [Fact]
    public async Task An_invitation_rings_the_phone_of_each_invited_employee_who_has_one_account_or_not_when_a_template_is_configured_and_the_deadline_stops_at_the_start()
    {
        var f = new Fixture(required: 3);
        f.ZnsSettings.WorkInvitationTemplateId = "123456";
        f.ZnsSettings.MiniAppUrl = "https://zalo.me/s/APP/";
        f.Plan.StartsAt = Now.AddMinutes(20);
        f.Lan.AccountId = Guid.NewGuid();
        f.Lan.PhoneNumber = "0912345678";
        f.Minh.PhoneNumber = "0987654321";
        f.Nam.AccountId = Guid.NewGuid();

        var result = await Build(f, Owner()).Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Lan.Id, f.Minh.Id, f.Nam.Id], 60), default);

        Assert.True(result.IsSuccess);
        // Minh has no account but a phone: the message rings it all the same. Nam has an account and no phone: nothing to ring.
        Assert.Equal(["84912345678", "84987654321"], f.Zns.Select(m => m.PhoneNumber).Order());
        var sent = f.Zns.Single(m => m.PhoneNumber == "84912345678");
        Assert.Equal(("84912345678", "123456"), (sent.PhoneNumber, sent.TemplateId));
        Assert.Equal("Lan", sent.Data["employee_name"]);
        Assert.Equal("KNL000001", sent.Data["plan_code"]);
        Assert.Equal($"https://zalo.me/s/APP/account/work-invitations?plan={f.Plan.Id}", sent.Data["link"]);
        Assert.All(f.Plan.Members, m => Assert.Equal(f.Plan.StartsAt, m.Deadline));
        Assert.Equal(f.Plan.StartsAt!.Value.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture), sent.Data["deadline"]);
    }

    [Fact]
    public async Task Without_a_template_nothing_is_sent_and_the_invitation_still_stands()
    {
        var f = new Fixture(required: 1);
        f.Lan.AccountId = Guid.NewGuid();
        f.Lan.PhoneNumber = "0912345678";

        var result = await Build(f, Owner()).Staffing.InviteAsync(f.Plan.Id, new InviteWorkDayPlanRequest([f.Lan.Id], null), default);

        Assert.True(result.IsSuccess);
        Assert.Empty(f.Zns);
        Assert.Contains(f.NoticeTypes, t => t == NotificationTypes.WorkDayPlanInvited);
    }

    [Fact]
    public async Task Confirming_for_an_employee_not_on_the_plan_puts_them_on_it_without_an_invitation_notice_or_a_message()
    {
        var f = new Fixture(required: 1);
        f.ZnsSettings.WorkInvitationTemplateId = "123456";
        f.Lan.AccountId = Guid.NewGuid();
        f.Lan.PhoneNumber = "0912345678";

        var result = await Build(f, Owner()).Staffing.ConfirmEmployeeAsync(f.Plan.Id, new ConfirmWorkDayEmployeeRequest(f.Lan.Id, "Gọi điện"), default);

        Assert.True(result.IsSuccess);
        var member = Assert.Single(f.Plan.Members);
        Assert.Equal((WorkDayMemberState.ConfirmedOnBehalf, "Gọi điện"), (member.State, member.Reason));
        Assert.Empty(f.Zns);
        Assert.DoesNotContain(NotificationTypes.WorkDayPlanInvited, f.NoticeTypes);
    }

    [Fact]
    public async Task The_members_of_a_plan_say_whether_they_have_an_account_and_whether_it_is_linked_to_zalo()
    {
        var f = new Fixture(required: 3);
        f.Lan.AccountId = Guid.NewGuid();
        f.Lan.Account = new Account { ZaloAccountId = "zalo-1" };
        f.Minh.AccountId = Guid.NewGuid();
        f.Minh.Account = new Account();
        f.Invited(f.Lan);
        f.Invited(f.Minh);
        f.Invited(f.Nam);

        var members = (await Build(f, Owner()).Staffing.ConfirmEmployeeAsync(f.Plan.Id, new ConfirmWorkDayEmployeeRequest(f.Nam.Id, "Gọi điện"), default)).Value!.Members!;

        Assert.Equal((true, true), (members.Single(m => m.Name == "Lan").HasAccount, members.Single(m => m.Name == "Lan").ZaloLinked));
        Assert.Equal((true, false), (members.Single(m => m.Name == "Minh").HasAccount, members.Single(m => m.Name == "Minh").ZaloLinked));
        Assert.Equal((false, false), (members.Single(m => m.Name == "Nam").HasAccount, members.Single(m => m.Name == "Nam").ZaloLinked));
    }

    [Fact]
    public async Task The_people_on_a_plan_are_told_when_it_is_cancelled_or_they_are_taken_off_and_the_unsuccessful_notice_has_its_own_type()
    {
        var f = new Fixture(required: 2);
        f.Lan.AccountId = Guid.NewGuid();
        var lan = f.Invited(f.Lan);
        lan.State = WorkDayMemberState.Accepted;
        f.Minh.AccountId = Guid.NewGuid();
        f.Invited(f.Minh);
        var services = Build(f, Owner());

        await services.Staffing.RemoveMemberAsync(f.Plan.Id, lan.Id, null, default);
        await services.Staffing.ReleaseAssignmentsAsync(f.Plan, default);

        Assert.Contains(f.Notices, n => n == "Bạn đã được gỡ khỏi kế hoạch");
        Assert.Contains(f.Notices, n => n == "Kế hoạch làm việc đã hủy");
        Assert.Contains(NotificationTypes.WorkDayPlanChanged, f.NoticeTypes);

        var g = new Fixture(required: 1);
        g.Invited(g.Lan);
        g.Minh.AccountId = Guid.NewGuid();
        var minh = g.Invited(g.Minh);
        var ended = await Build(g, Owner()).Staffing.ConfirmEmployeeAsync(g.Plan.Id, new ConfirmWorkDayEmployeeRequest(g.Nam.Id, "Gọi điện"), default);
        Assert.True(ended.IsSuccess);
        Assert.Equal(WorkDayMemberState.Unsuccessful, minh.State);
        Assert.Contains(NotificationTypes.WorkDayPlanUnsuccessful, g.NoticeTypes);
        Assert.DoesNotContain(NotificationTypes.WorkDayPlanInvited, g.NoticeTypes);
    }
}
