using System.Globalization;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The notifications of a recorded harvest, saved with it and pushed after it commits. A harvest is operational, so an Owner is not told of their own action (PM decision OMTS-216);
/// a Zone Manager who finishes the last lane does get the reminder, as AC-13 says the Zone Managers of the zone receive it.
/// </summary>
public sealed class HarvestLotNotifier(IZoneRecipientQuery recipients, OwnerActorRecipientFilter ownerActorFilter, INotificationDispatcher notifications)
{
    private const string LotRecordedTitle = "New harvest lot";
    private const string CloseReminderTitle = "Reminder to close a cultivation cycle";
    private const string AutoCloseWarningTitle = "Harvest lot closing automatically";
    private const string AutoCloseHeldTitle = "Lô chưa tự đóng vì còn kg giữ cho đơn";
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>MSG-HARVEST-01 to the Cooperative Owners (BF-03 step 7); not on a correction. <paramref name="planCode"/> is the harvest plan the lot was recorded from, named in the text.</summary>
    public async Task LotRecordedAsync(HarvestLot lot, Raft raft, Guid recorder, CancellationToken cancellationToken, string? planCode = null)
    {
        var told = await ownerActorFilter.WithoutOwnerActorAsync(await recipients.GetCooperativeOwnersAsync(cancellationToken), recorder, cancellationToken);
        await notifications.NotifyAsync(
            told,
            new NotificationContent(
                NotificationTypes.HarvestLotRecorded,
                LotRecordedTitle,
                UserMessages.HarvestLotRecorded(raft.Code, lot.HarvestDate, lot.LotCode, lot.CageCount, lot.EstimatedKg, planCode),
                new RelatedRecord(RelatedRecordTypes.HarvestLot, lot.Id, lot.LotCode)),
            cancellationToken);
    }

    /// <summary>
    /// MSG-HARVEST-05 to the Zone Managers of the zone, or to the Cooperative Owners when it has none (GFR-05); pushed unless turned off. The check has no actor, so nobody is left out.
    /// False when there is nobody to tell.
    /// </summary>
    public async Task<bool> AutoCloseWarningAsync(HarvestLot lot, Raft raft, DateOnly closeDate, CancellationToken cancellationToken)
    {
        var told = await recipients.GetZoneManagersOrOwnersAsync(raft.ZoneId, cancellationToken);
        if (told.Count == 0)
        {
            return false;
        }

        await notifications.NotifyAsync(
            told,
            new NotificationContent(
                NotificationTypes.HarvestLotAutoCloseWarning,
                AutoCloseWarningTitle,
                UserMessages.HarvestLotAutoCloseWarning(lot.LotCode, raft.Code, closeDate),
                new RelatedRecord(RelatedRecordTypes.HarvestLot, lot.Id, lot.LotCode)),
            cancellationToken);
        return true;
    }

    /// <summary>
    /// To the Cooperative Owners: the lot is due to close automatically but kg are still reserved for the order of a sheet, so it stays open until they are sold or the Owner closes it by hand. A ready Vietnamese sentence,
    /// as the other notices of weighing sheets, since the SRS has no code for it. The check has no actor, so nobody is left out. False when there is nobody to tell.
    /// </summary>
    public async Task<bool> AutoCloseHeldAsync(HarvestLot lot, Raft raft, decimal reservedKg, CancellationToken cancellationToken)
    {
        var told = await recipients.GetCooperativeOwnersAsync(cancellationToken);
        if (told.Count == 0)
        {
            return false;
        }

        var text = $"Lô {lot.LotCode} (bè {raft.Code}) đã đến hạn tự động đóng nhưng còn {reservedKg.ToString("#,##0.###", Vietnamese)} kg đang giữ cho đơn hàng chưa lập hóa đơn nên chưa đóng. "
            + "Hãy lập hóa đơn cho đơn đó, hoặc tự đóng lô nếu không bán nữa.";
        await notifications.NotifyAsync(
            told, NotificationTypes.HarvestLotAutoCloseWarning, AutoCloseHeldTitle, text, RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);
        return true;
    }

    /// <summary>MSG-CYCLE-08 to the Zone Managers of the zone, or to the Cooperative Owners when it has none; always pushed (BR-CYCLE-07, BR-ACCOUNT-11).</summary>
    public async Task CloseReminderAsync(CultivationCycle cycle, Raft raft, Guid recorder, CancellationToken cancellationToken)
    {
        var told = await ownerActorFilter.WithoutOwnerActorAsync(await recipients.GetZoneManagersOrOwnersAsync(raft.ZoneId, cancellationToken), recorder, cancellationToken);
        await notifications.NotifyAsync(
            told,
            new NotificationContent(
                NotificationTypes.CycleCloseReminder,
                CloseReminderTitle,
                UserMessages.CycleCloseReminder(raft.Code),
                new RelatedRecord(RelatedRecordTypes.CultivationCycle, cycle.Id, raft.Code)),
            cancellationToken);
    }
}
