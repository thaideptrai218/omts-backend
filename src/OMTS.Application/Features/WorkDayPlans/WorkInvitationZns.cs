using System.Globalization;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Validation;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// "Zalo:Zns" section: the ZNS message that rings the phone of an invited employee (owner decision of 01/12/2026). <c>WorkInvitationTemplateId</c> is the id of the approved template "Lời mời làm việc"; while it
/// is empty no message is sent and the invitation stays in the in-app inbox only. <c>MiniAppUrl</c> is the address of the OMTS Mini App (https://zalo.me/s/&lt;app id&gt;), the base of the link in the message.
/// </summary>
public sealed class WorkInvitationZnsOptions
{
    public const string SectionName = "Zalo:Zns";

    public string WorkInvitationTemplateId { get; set; } = "";

    public string MiniAppUrl { get; set; } = "";

    /// <summary>The id of the approved template "Lệnh làm việc" that rings the phone of the person in charge when someone else locks their plan; empty = no message.</summary>
    public string WorkOrderTemplateId { get; set; } = "";
}

/// <summary>
/// Queues the ZNS "Lời mời làm việc" for each invited employee who has a phone number (an account is not needed: the message rings the phone of whoever has Zalo), after the invitation was saved; a background sender
/// delivers it, so the request does not wait for Zalo. No template configured, or no valid phone: nothing is queued and the invitation stands. The template parameters: <c>employee_name</c>, <c>plan_code</c>, <c>job</c>, <c>place</c>, <c>start_time</c>, <c>deadline</c> and <c>link</c> (the Mini
/// App screen of the invitation, <c>/account/work-invitations?plan=&lt;plan id&gt;</c>).
/// </summary>
public sealed class WorkInvitationZns(IOptions<WorkInvitationZnsOptions> options, IZnsOutbox outbox)
{
    private const int MaxValueLength = 100;
    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);

    /// <summary>Queues a message for each of the members who has a valid phone number; returns how many.</summary>
    public int Queue(WorkDayPlan plan, IEnumerable<WorkDayPlanMember> members, DateTimeOffset deadline)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.WorkInvitationTemplateId))
        {
            return 0;
        }

        var queued = 0;
        foreach (var member in members)
        {
            if (ZnsPhone(member.Employee.PhoneNumber) is not { } phone)
            {
                continue;
            }

            outbox.Enqueue(new ZnsMessage(phone, settings.WorkInvitationTemplateId.Trim(), DataOf(plan, member, deadline, settings), $"work-invitation-{plan.Id:N}-{member.Id:N}"));
            queued++;
        }

        return queued;
    }

    /// <summary>
    /// Queues the ZNS "Lệnh làm việc" for the person in charge of a plan someone else locked, when <c>WorkOrderTemplateId</c> is set and their account has a valid phone. Parameters <c>responsible_name</c>,
    /// <c>plan_code</c>, <c>job</c>, <c>place</c>, <c>start_time</c>, <c>crew_count</c> and <c>link</c> (<c>{MiniAppUrl}/manage/work-plans?plan={plan id}</c>, the plan detail of the Mini App). Returns whether it was queued.
    /// </summary>
    public bool QueueWorkOrder(WorkDayPlan plan, Guid? actor)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.WorkOrderTemplateId) || plan.ResponsibleAccountId == actor || ZnsPhone(plan.ResponsibleAccount.PhoneNumber) is not { } phone)
        {
            return false;
        }

        var start = plan.StartsAt is { } at
            ? at.ToOffset(BusinessOffset).ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture)
            : plan.WorkDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        outbox.Enqueue(new ZnsMessage(
            phone, settings.WorkOrderTemplateId.Trim(),
            new Dictionary<string, string>
            {
                ["responsible_name"] = Cut(plan.ResponsibleAccount.DisplayName),
                ["plan_code"] = Cut(plan.Code),
                ["job"] = Cut(plan.JobType?.Name ?? WorkDayPlanNotifier.WorkOf(plan)),
                ["place"] = Cut(WorkDayPlanNotifier.PlaceOf(plan)),
                ["start_time"] = start,
                ["crew_count"] = plan.Members.Count(m => m.IsConfirmed).ToString(CultureInfo.InvariantCulture),
                ["link"] = string.IsNullOrWhiteSpace(settings.MiniAppUrl) ? string.Empty : $"{settings.MiniAppUrl.Trim().TrimEnd('/')}/manage/work-plans?plan={plan.Id}",
            },
            $"work-order-{plan.Id:N}"));
        return true;
    }

    /// <summary>The international form Zalo asks for (84912345678) of a Vietnamese number; null for a number that is not one.</summary>
    public static string? ZnsPhone(string? phone) => PhoneNumbers.Normalize(phone) is { } local ? "84" + local[1..] : null;

    private static Dictionary<string, string> DataOf(WorkDayPlan plan, WorkDayPlanMember member, DateTimeOffset deadline, WorkInvitationZnsOptions settings)
    {
        var start = plan.StartsAt is { } at
            ? at.ToOffset(BusinessOffset).ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture)
            : plan.WorkDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var link = string.IsNullOrWhiteSpace(settings.MiniAppUrl) ? string.Empty : $"{settings.MiniAppUrl.Trim().TrimEnd('/')}/account/work-invitations?plan={plan.Id}";
        return new Dictionary<string, string>
        {
            ["employee_name"] = Cut(member.Employee.FullName),
            ["plan_code"] = Cut(plan.Code),
            ["job"] = Cut(plan.JobType?.Name ?? WorkDayPlanNotifier.WorkOf(plan)),
            ["place"] = Cut(WorkDayPlanNotifier.PlaceOf(plan)),
            ["start_time"] = start,
            ["deadline"] = deadline.ToOffset(BusinessOffset).ToString("HH:mm dd/MM/yyyy", CultureInfo.InvariantCulture),
            ["link"] = link,
        };
    }

    private static string Cut(string text) => text.Length <= MaxValueLength ? text : text[..MaxValueLength];
}
