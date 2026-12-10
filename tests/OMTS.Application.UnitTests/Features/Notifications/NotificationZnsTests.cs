using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Notifications;

/// <summary>The ZNS message of a notification: the template of the recipient's kind of account, with the parameters and the lengths it was registered with.</summary>
public class NotificationZnsTests
{
    private const string TraderTemplate = "trader-template";
    private const string StaffTemplate = "staff-template";
    private const string Phone = "0912345678";

    private static readonly DateTimeOffset Now = new(2026, 12, 20, 6, 1, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_trader_gets_the_trader_template_with_their_customer_code()
    {
        var push = Push(NotificationTypes.PurchaseRequestResponse);

        var message = await MessageAsync(new(SubjectType.Trader, "Ngô Minh Sơn", Phone, "KH000123"), push);

        Assert.NotNull(message);
        Assert.Equal(("84912345678", TraderTemplate, $"notice{push.NotificationId:N}"), (message.PhoneNumber, message.TemplateId, message.TrackingId));
        Assert.True(message.TrackingId.Length <= 48);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["customer_name"] = "Ngô Minh Sơn",
                ["customer_code"] = "KH000123",
                ["notification_type"] = "HTX phản hồi yêu cầu mua",
                ["sent_time"] = "13:01:00 20/12/2026",
            },
            message.Data);
    }

    [Fact]
    public async Task A_staff_member_gets_the_staff_template_which_has_no_customer_code()
    {
        var message = await MessageAsync(new(SubjectType.Staff, "Ngô Minh Sơn", Phone, null), Push(NotificationTypes.HarvestPlanAssigned));

        Assert.NotNull(message);
        Assert.Equal(("84912345678", StaffTemplate), (message.PhoneNumber, message.TemplateId));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["customer_name"] = "Ngô Minh Sơn",
                ["notification_type"] = "Kế hoạch thu hoạch mới",
                ["sent_time"] = "13:01:00 20/12/2026",
            },
            message.Data);
    }

    // Zalo refuses the whole message for a value longer than its parameter allows.
    [Fact]
    public async Task A_name_longer_than_the_template_allows_is_cut()
    {
        var message = await MessageAsync(new(SubjectType.Staff, new string('A', 45), Phone, null), Push(NotificationTypes.WorkDayPlanChanged));

        Assert.Equal(new string('A', 30), message!.Data["customer_name"]);
    }

    [Fact]
    public async Task Nothing_is_sent_to_the_owner_or_to_an_account_that_cannot_be_reached()
    {
        var push = Push(NotificationTypes.WaterAlert);

        Assert.Null(await MessageAsync(new(SubjectType.CooperativeOwner, "Owner", Phone, null), push));
        Assert.Null(await MessageAsync(new(SubjectType.Staff, "Staff", null, null), push));
        Assert.Null(await MessageAsync(new(SubjectType.Staff, "Staff", "12345", null), push));
        Assert.Null(await MessageAsync(new(SubjectType.Trader, "Trader", Phone, null), push));
        Assert.Null(await MessageAsync(null, push));
        Assert.Null(await MessageAsync(new(SubjectType.Staff, "Staff", Phone, null), push with { RecipientAccountId = null }));
    }

    [Fact]
    public async Task Nothing_is_sent_while_the_template_is_not_set()
    {
        var none = new NotificationZnsOptions();

        Assert.Null(await MessageAsync(new(SubjectType.Trader, "Trader", Phone, "KH000123"), Push(NotificationTypes.PurchaseRequestResponse), none));
        Assert.Null(await MessageAsync(new(SubjectType.Staff, "Staff", Phone, null), Push(NotificationTypes.WaterAlert), none));
    }

    [Theory]
    [InlineData(NotificationTypes.WorkDayPlanInvited)]
    [InlineData(NotificationTypes.WorkDayPlanOrder)]
    public async Task A_notification_with_a_template_of_its_own_is_not_rung_twice(string type)
    {
        var staff = new NotificationZnsRecipient(SubjectType.Staff, "Staff", Phone, null);

        Assert.NotNull(await MessageAsync(staff, Push(type)));
        Assert.Null(await MessageAsync(staff, Push(type), work: new WorkInvitationZnsOptions { WorkInvitationTemplateId = "invitation", WorkOrderTemplateId = "order" }));
    }

    [Fact]
    public void Every_type_traders_or_staff_are_rung_for_has_a_label_that_fits()
    {
        var rung = NotificationTypes.All.Where(t => t.PushPolicy != NotificationPushPolicy.NeverPush && t.Roles.Any(r => r != NotificationRole.CooperativeOwner)).Select(t => t.Code).ToList();

        Assert.Empty(rung.Where(t => !NotificationZnsLabels.Names(t)));
        Assert.Empty(NotificationTypes.All.Select(t => NotificationZnsLabels.Of(t.Code)).Where(l => l.Length > NotificationZnsLabels.MaxLength));
    }

    private static PushMessage Push(string type) => new(Guid.NewGuid(), type, "Title", "Body", null, null, Guid.NewGuid());

    private static Task<ZnsMessage?> MessageAsync(NotificationZnsRecipient? recipient, PushMessage push, NotificationZnsOptions? options = null, WorkInvitationZnsOptions? work = null) =>
        new NotificationZns(
            Options.Create(options ?? new NotificationZnsOptions { TraderNotificationTemplateId = TraderTemplate, StaffNotificationTemplateId = StaffTemplate }),
            Options.Create(work ?? new WorkInvitationZnsOptions()),
            new OneRecipient(recipient),
            new FixedTimeProvider(Now)).MessageAsync(push, CancellationToken.None);

    private sealed class OneRecipient(NotificationZnsRecipient? recipient) : INotificationZnsRecipientQuery
    {
        public Task<NotificationZnsRecipient?> FindAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(recipient);
    }
}
