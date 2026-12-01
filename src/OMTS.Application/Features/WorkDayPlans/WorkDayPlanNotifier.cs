using System.Globalization;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The in-app notices of a work-day plan, saved with the change. The person in charge hears when the plan is full, short again, short after invitations expired or started while short; an invited employee is told of the
/// invitation, when it did not succeed (its own type) and when the plan changes under them (<see cref="NotificationTypes.WorkDayPlanChanged"/>: cancelled, taken off, new day, time or place, locked, opened again).
/// Nobody is told of their own action.
/// </summary>
public sealed class WorkDayPlanNotifier(INotificationDispatcher notifications)
{
    private const string StaffingTitle = "Kế hoạch ngày làm";

    public static string WorkOf(WorkDayPlan plan) => plan.Kind switch
    {
        WorkDayPlanKind.Harvest => "thu hoạch",
        WorkDayPlanKind.Nursery => "ươm giống",
        WorkDayPlanKind.Other => plan.JobType?.Name.ToLowerInvariant() ?? "việc khác",
        _ => "thả giống",
    };

    public static string PlaceOf(WorkDayPlan plan) => plan.Raft is { } raft ? $"bè {raft.Code}" : $"vùng {plan.Zone.Code}";

    private static string DayOf(WorkDayPlan plan) => plan.WorkDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private string Head(WorkDayPlan plan) => $"Kế hoạch {WorkOf(plan)} {plan.Code} ngày {DayOf(plan)}, {PlaceOf(plan)}";

    /// <summary>The employees are asked to take part; each account is told once. An employee without an account is not told: the Zone Manager or the Owner calls them and confirms for them.</summary>
    public Task InvitedAsync(WorkDayPlan plan, IReadOnlyCollection<Guid> employeeAccountIds, DateTimeOffset deadline, CancellationToken cancellationToken) =>
        Send(employeeAccountIds, NotificationTypes.WorkDayPlanInvited, "Lời mời làm việc", plan,
            $"{Head(plan)}: bạn được mời tham gia. Hạn trả lời {deadline.ToOffset(TimeSpan.FromHours(7)):HH:mm dd/MM/yyyy}.", cancellationToken);

    /// <summary>A pending invitation ended because the plan has all the people it needs, or was locked.</summary>
    public Task UnsuccessfulAsync(WorkDayPlan plan, IReadOnlyCollection<Guid> employeeAccountIds, CancellationToken cancellationToken) =>
        Send(employeeAccountIds, NotificationTypes.WorkDayPlanUnsuccessful, "Lời mời không thành công", plan,
            plan.Status == WorkDayPlanStatus.Locked
                ? $"{Head(plan)} đã chốt lịch nên lời mời của bạn không thành công."
                : $"{Head(plan)} đã đủ người nên lời mời của bạn không thành công.", cancellationToken);

    /// <summary>The plan is cancelled: the people on it (invited or confirmed) are told.</summary>
    public Task CancelledForMembersAsync(WorkDayPlan plan, IReadOnlyCollection<Guid> employeeAccountIds, CancellationToken cancellationToken) =>
        Send(employeeAccountIds, NotificationTypes.WorkDayPlanChanged, "Kế hoạch làm việc đã hủy", plan, $"{Head(plan)} đã bị hủy.", cancellationToken);

    /// <summary>The person is taken off the plan.</summary>
    public Task RemovedAsync(WorkDayPlan plan, Guid? employeeAccountId, CancellationToken cancellationToken) =>
        Send(employeeAccountId is { } id ? [id] : [], NotificationTypes.WorkDayPlanChanged, "Bạn đã được gỡ khỏi kế hoạch", plan,
            $"Bạn không còn trong kế hoạch {WorkOf(plan)} {plan.Code} ngày {DayOf(plan)}, {PlaceOf(plan)}.", cancellationToken);

    /// <summary>The day, the time or the place of the plan changed: the people on it are told what it is now.</summary>
    public Task ChangedAsync(WorkDayPlan plan, IReadOnlyCollection<Guid> employeeAccountIds, CancellationToken cancellationToken) =>
        Send(employeeAccountIds, NotificationTypes.WorkDayPlanChanged, "Kế hoạch làm việc thay đổi", plan,
            $"{Head(plan)} đã thay đổi{StartOf(plan)}. Hãy xem lại lịch làm việc.", cancellationToken);

    /// <summary>The team is fixed ("Đã chốt"): the people who accepted are told.</summary>
    public Task LockedAsync(WorkDayPlan plan, IReadOnlyCollection<Guid> employeeAccountIds, CancellationToken cancellationToken) =>
        Send(employeeAccountIds, NotificationTypes.WorkDayPlanChanged, "Lịch đã chốt", plan, $"{Head(plan)} đã chốt lịch{StartOf(plan)}.", cancellationToken);

    /// <summary>
    /// The plan was locked by someone else than its person in charge: the person in charge gets the work order, with the job, the place, the day and start, the crew and what to do on arrival. Not sent to the person who locked it.
    /// </summary>
    public Task WorkOrderAsync(WorkDayPlan plan, Guid? actor, CancellationToken cancellationToken)
    {
        var crew = plan.Members.Where(m => m.IsConfirmed).Select(m => m.Employee.FullName).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        var people = crew.Count == 0 ? "chưa có người" : $"{crew.Count} người: {string.Join(", ", crew)}";
        return plan.ResponsibleAccountId == actor
            ? Task.CompletedTask
            : Send([plan.ResponsibleAccountId], NotificationTypes.WorkDayPlanOrder, $"Lệnh làm việc {plan.Code}", plan,
                $"Việc {WorkOf(plan)}, {PlaceOf(plan)}, ngày {DayOf(plan)}{StartOf(plan)}. Đội ({people}). Tới nơi thì mở điểm danh vào ca.", cancellationToken);
    }

    /// <summary>A locked plan is open again (to add people).</summary>
    public Task UnlockedAsync(WorkDayPlan plan, IReadOnlyCollection<Guid> employeeAccountIds, CancellationToken cancellationToken) =>
        Send(employeeAccountIds, NotificationTypes.WorkDayPlanChanged, "Lịch được mở lại", plan, $"{Head(plan)} được mở lại để thêm người; lịch có thể thay đổi.", cancellationToken);

    /// <summary>The plan was locked, started or handed out while short of people: the person in charge is reminded, nothing is blocked.</summary>
    public Task WorkingShortAsync(WorkDayPlan plan, string what, Guid? actor, CancellationToken cancellationToken) =>
        WorkDayPlanRules.Missing(plan) == 0
            ? Task.CompletedTask
            : Responsible(plan, actor, "Thiếu người", $"{Head(plan)} {what} khi còn thiếu {WorkDayPlanRules.Missing(plan)} người ({WorkDayPlanRules.Present(plan)}/{plan.RequiredPeople}).", cancellationToken);

    private static string StartOf(WorkDayPlan plan) =>
        plan.StartsAt is { } start ? $", bắt đầu {start.ToOffset(TimeSpan.FromHours(7)).ToString("HH:mm", CultureInfo.InvariantCulture)}" : string.Empty;

    /// <summary>An invited employee answered in the app; the person in charge hears it with what is still missing. Not sent when the answer filled the plan: "Đã đủ người" says it.</summary>
    public Task AnsweredAsync(WorkDayPlan plan, WorkDayPlanMember member, Guid? actor, CancellationToken cancellationToken)
    {
        var accepted = member.State == WorkDayMemberState.Accepted;
        var reason = string.IsNullOrEmpty(member.Reason) ? string.Empty : $" Lý do: {member.Reason}";
        return Responsible(plan, actor, accepted ? "Có người nhận việc" : "Có người từ chối",
            $"{Head(plan)}: {member.Employee.FullName} {(accepted ? "nhận lời mời" : "từ chối lời mời")}, còn thiếu {WorkDayPlanRules.Missing(plan)} người.{reason}", cancellationToken);
    }

    public Task ReadyAsync(WorkDayPlan plan, Guid? actor, CancellationToken cancellationToken) =>
        Responsible(plan, actor, "Đã đủ người", $"{Head(plan)} đã đủ người ({WorkDayPlanRules.Present(plan)}/{plan.RequiredPeople}).", cancellationToken);

    public Task ShortAgainAsync(WorkDayPlan plan, Guid? actor, CancellationToken cancellationToken) =>
        Responsible(plan, actor, "Chưa đủ người", $"{Head(plan)} chưa đủ người: còn thiếu {WorkDayPlanRules.Missing(plan)}.", cancellationToken);

    /// <summary>Invitations expired and the plan is still short: "còn thiếu n".</summary>
    public Task ExpiredAsync(WorkDayPlan plan, int expired, CancellationToken cancellationToken) =>
        Responsible(plan, null, "Lời mời hết hạn", $"{Head(plan)}: {expired} lời mời hết hạn, còn thiếu {WorkDayPlanRules.Missing(plan)} người.", cancellationToken);

    public Task CancelledAsync(WorkDayPlan plan, Guid? actor, CancellationToken cancellationToken) =>
        Responsible(plan, actor, "Kế hoạch đã hủy", $"{Head(plan)} đã bị hủy.", cancellationToken);

    private Task Responsible(WorkDayPlan plan, Guid? actor, string title, string text, CancellationToken cancellationToken) =>
        plan.ResponsibleAccountId == actor
            ? Task.CompletedTask
            : Send([plan.ResponsibleAccountId], NotificationTypes.WorkDayPlanStaffing, $"{StaffingTitle}: {title}", plan, text, cancellationToken);

    private Task Send(IReadOnlyCollection<Guid> recipients, string type, string title, WorkDayPlan plan, string text, CancellationToken cancellationToken) =>
        recipients.Count == 0
            ? Task.CompletedTask
            : notifications.NotifyAsync(recipients, type, title, text, nameof(WorkDayPlan), plan.Code, false, cancellationToken, plan.Id);
}
