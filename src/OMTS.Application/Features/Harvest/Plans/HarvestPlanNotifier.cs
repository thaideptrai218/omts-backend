using System.Globalization;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>A line still to harvest that got more work; <paramref name="ExtraCages"/> is null when no number was added.</summary>
public sealed record ExtraHarvestWork(HarvestPlanLine Line, decimal? ExtraCages);

/// <summary>
/// The notifications of a harvest plan, saved with the change and pushed after it commits. The Owner is not told of their own action (operational notice, PM decision OMTS-216), so an Owner who confirms a plan
/// in a zone with no Zone Manager, or who leaves lanes out, tells nobody but the other Owners.
/// </summary>
public sealed class HarvestPlanNotifier(IZoneRecipientQuery recipients, OwnerActorRecipientFilter ownerActorFilter, INotificationDispatcher notifications)
{
    private const string AssignedTitle = "Kế hoạch thu hoạch đã chốt";
    private const string LanesSkippedTitle = "Harvest plan lanes left out";
    private const string ExtraWorkTitle = "Chuyến thu hoạch có thêm hàng";

    /// <summary>
    /// MSG-PLAN-05 ("đã chốt") to the Zone Managers of every one of <paramref name="zoneIds"/> (the zones of the plan, or the zones a change newly brought in), or to the Owners for a zone with none. Someone in several of the zones gets
    /// one notice naming them all, with the number of lines of those zones.
    /// </summary>
    public async Task AssignedAsync(HarvestPlan plan, IReadOnlyCollection<Guid> zoneIds, Guid actor, CancellationToken cancellationToken)
    {
        var zonesOf = new Dictionary<Guid, SortedSet<Guid>>();
        foreach (var zoneId in zoneIds.Distinct())
        {
            foreach (var recipient in await recipients.GetZoneManagersOrOwnersAsync(zoneId, cancellationToken))
            {
                if (!zonesOf.TryGetValue(recipient, out var zones))
                {
                    zonesOf[recipient] = zones = [];
                }

                zones.Add(zoneId);
            }
        }

        foreach (var group in zonesOf.GroupBy(r => string.Join(',', r.Value)))
        {
            var zones = group.First().Value;
            var told = await ownerActorFilter.WithoutOwnerActorAsync(group.Select(r => r.Key).ToList(), actor, cancellationToken);
            var lines = plan.Lines.Where(l => zones.Contains(l.Raft.ZoneId)).ToList();
            var codes = lines.Select(l => l.Raft.Zone.Code).Distinct().Order().ToList();
            await notifications.NotifyAsync(
                told,
                new NotificationContent(
                    NotificationTypes.HarvestPlanAssigned,
                    AssignedTitle,
                    UserMessages.PlanAssignedNotice(plan.Code, string.Join(", ", codes), plan.PlannedAt, lines.Count),
                    new RelatedRecord(RelatedRecordTypes.HarvestPlan, plan.Id, plan.Code)),
                cancellationToken);
        }
    }

    /// <summary>
    /// Tells the person in charge of the work-day plan of each line that got more work (not themselves). The SRS has no message for it, so it is a generic notice (<c>MINI_APP_NOTIFICATION</c>) of the staffing type of
    /// work-day plans, whose title and sentence both clients show as sent; it opens the work-day plan of the line.
    /// </summary>
    public async Task ExtraWorkAsync(HarvestPlan plan, IReadOnlyList<string> orderCodes, IReadOnlyList<ExtraHarvestWork> work, Guid actor, CancellationToken cancellationToken)
    {
        foreach (var item in work)
        {
            if (item.Line.WorkDayPlan is not { } crew || crew.ResponsibleAccountId == actor)
            {
                continue;
            }

            await notifications.NotifyAsync(
                [crew.ResponsibleAccountId],
                new NotificationContent(
                    NotificationTypes.WorkDayPlanStaffing,
                    ExtraWorkTitle,
                    UserMessages.MiniAppNotification(ExtraWorkText(plan.Code, orderCodes, item)),
                    new RelatedRecord(nameof(WorkDayPlan), crew.Id, crew.Code)),
                cancellationToken);
        }
    }

    private static string ExtraWorkText(string planCode, IReadOnlyList<string> orderCodes, ExtraHarvestWork work)
    {
        static string Cages(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        var forOrders = orderCodes.Count > 0 ? $" cho đơn {string.Join(", ", orderCodes)}" : string.Empty;
        var extra = work.ExtraCages is { } more ? $" thu thêm {Cages(more)} lồng" : string.Empty;
        var expected = work.Line.ExpectedCageCount is { } total ? $" (dự kiến {Cages(total)} lồng)" : string.Empty;
        return $"Kế hoạch thu hoạch {planCode} có thêm hàng{forOrders}: bè {work.Line.Raft.Code}{extra}{expected}. Hãy thu đủ trước khi ghi lô, vì số lồng của lô khóa ngay khi ghi.";
    }

    /// <summary>MSG-PLAN-06 to the Owners: lanes of a raft will not be harvested, with the reason.</summary>
    public async Task LanesSkippedAsync(HarvestPlan plan, HarvestPlanLine line, IReadOnlyList<int> laneNumbers, string reason, Guid actor, CancellationToken cancellationToken)
    {
        var told = await ownerActorFilter.WithoutOwnerActorAsync(await recipients.GetCooperativeOwnersAsync(cancellationToken), actor, cancellationToken);
        await notifications.NotifyAsync(
            told,
            new NotificationContent(
                NotificationTypes.HarvestPlanLanesSkipped,
                LanesSkippedTitle,
                UserMessages.PlanLanesSkippedNotice(plan.Code, line.Raft.Code, laneNumbers, reason),
                new RelatedRecord(RelatedRecordTypes.HarvestPlan, plan.Id, plan.Code)),
            cancellationToken);
    }
}
