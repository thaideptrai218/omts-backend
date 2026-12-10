using Microsoft.Extensions.Options;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Notifications;

/// <summary>
/// The ZNS message that rings the phone of the recipient of a notification: the template of its kind of account (<see cref="NotificationZnsOptions"/>), sent to the phone number of the
/// account. It only says what the notification is about; the content is read in the Mini App.
/// </summary>
public sealed class NotificationZns(
    IOptions<NotificationZnsOptions> options, IOptions<WorkInvitationZnsOptions> workOptions, INotificationZnsRecipientQuery recipients, TimeProvider timeProvider)
{
    private const int MaxNameLength = 30;
    private const int MaxCodeLength = 30;

    /// <summary>
    /// Null when nothing is sent: no template for the kind of account (the Cooperative Owner has none), no valid phone number, a trader with no customer code, or a notification that
    /// already rings the phone with a template of its own.
    /// </summary>
    public async Task<ZnsMessage?> MessageAsync(PushMessage push, CancellationToken cancellationToken)
    {
        if (HasItsOwnTemplate(push.Type)
            || push.RecipientAccountId is not { } accountId
            || await recipients.FindAsync(accountId, cancellationToken) is not { } recipient
            || WorkInvitationZns.ZnsPhone(recipient.PhoneNumber) is not { } phone)
        {
            return null;
        }

        var data = new Dictionary<string, string>
        {
            ["customer_name"] = ZnsValues.Text(recipient.DisplayName, MaxNameLength),
            ["notification_type"] = NotificationZnsLabels.Of(push.Type),
            ["sent_time"] = ZnsValues.Time(timeProvider.GetUtcNow()),
        };
        string template;
        switch (recipient.SubjectType)
        {
            case SubjectType.Trader when !string.IsNullOrWhiteSpace(recipient.CustomerCode):
                template = options.Value.TraderNotificationTemplateId;
                data["customer_code"] = ZnsValues.Text(recipient.CustomerCode, MaxCodeLength);
                break;
            case SubjectType.Staff:
                template = options.Value.StaffNotificationTemplateId;
                break;
            default:
                return null;
        }

        return string.IsNullOrWhiteSpace(template) ? null : new ZnsMessage(phone, template.Trim(), data, $"notice{push.NotificationId ?? Guid.NewGuid():N}");
    }

    // WorkInvitationZns sends these two itself once their template is set: one message for one action.
    private bool HasItsOwnTemplate(string type) => type switch
    {
        NotificationTypes.WorkDayPlanInvited => !string.IsNullOrWhiteSpace(workOptions.Value.WorkInvitationTemplateId),
        NotificationTypes.WorkDayPlanOrder => !string.IsNullOrWhiteSpace(workOptions.Value.WorkOrderTemplateId),
        _ => false,
    };
}
