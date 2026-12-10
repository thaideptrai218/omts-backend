namespace OMTS.Application.Features.Notifications;

/// <summary>
/// "Zalo:Zns" section: the two approved templates that ring the phone of the recipient of a notification (<c>Push:Provider</c> = <c>Zns</c>). An empty id sends nothing to that kind of
/// account; the notification stays in its list.
/// </summary>
public sealed class NotificationZnsOptions
{
    public const string SectionName = "Zalo:Zns";

    /// <summary>The template for traders: <c>customer_name</c>, <c>customer_code</c>, <c>notification_type</c>, <c>sent_time</c>.</summary>
    public string TraderNotificationTemplateId { get; set; } = "";

    /// <summary>The template for staff (Zone Managers, Accountants, employees): <c>customer_name</c>, <c>notification_type</c>, <c>sent_time</c>.</summary>
    public string StaffNotificationTemplateId { get; set; } = "";
}
