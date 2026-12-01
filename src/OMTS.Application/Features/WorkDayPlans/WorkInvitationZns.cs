using System.Globalization;
using Microsoft.Extensions.Logging;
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
}

/// <summary>
/// Sends the ZNS "Lời mời làm việc" to each invited employee who has an account and a phone number, after the invitation was saved. A message that cannot be sent (no template configured, no account or phone, the
/// provider refuses) is skipped or logged and never stops the invitation. The template parameters: <c>employee_name</c>, <c>plan_code</c>, <c>job</c>, <c>place</c>, <c>start_time</c>, <c>deadline</c> and <c>link</c> (the Mini
/// App screen of the invitation, <c>/account/work-invitations?plan=&lt;plan id&gt;</c>).
/// </summary>
public sealed class WorkInvitationZns(IOptions<WorkInvitationZnsOptions> options, IZnsSender sender, ILogger<WorkInvitationZns> logger)
{
    private const int MaxValueLength = 100;
    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);

    /// <summary>Sends to the members, one message each; returns how many the provider accepted.</summary>
    public async Task<int> SendAsync(WorkDayPlan plan, IEnumerable<WorkDayPlanMember> members, DateTimeOffset deadline, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.WorkInvitationTemplateId))
        {
            return 0;
        }

        var sent = 0;
        foreach (var member in members)
        {
            if (member.Employee.AccountId is null || ZnsPhone(member.Employee.PhoneNumber) is not { } phone)
            {
                continue;
            }

            try
            {
                var result = await sender.SendAsync(
                    new ZnsMessage(phone, settings.WorkInvitationTemplateId.Trim(), DataOf(plan, member, deadline, settings), $"work-invitation-{plan.Id:N}-{member.Id:N}"), cancellationToken);
                if (result.Succeeded)
                {
                    sent++;
                }
                else
                {
                    logger.LogWarning("The ZNS invitation to {Employee} for plan {Plan} was not sent: {Error}", member.Employee.Code, plan.Code, result.ErrorCode);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "The ZNS invitation to {Employee} for plan {Plan} failed", member.Employee.Code, plan.Code);
            }
        }

        return sent;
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
