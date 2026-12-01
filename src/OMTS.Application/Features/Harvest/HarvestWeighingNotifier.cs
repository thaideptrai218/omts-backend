using System.Globalization;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The notices of the weighing sent back and forth between the cooperative and the trader of a lot (owner decision of 02/12/2026), saved with the change and pushed after it commits. They carry a
/// ready Vietnamese sentence, as the other Mini App notices, since the SRS has no code for them yet.
/// </summary>
public sealed class HarvestWeighingNotifier(IZoneRecipientQuery recipients, INotificationDispatcher notifications)
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>To the trader: the weighing was completed (sent), and the answers to their latest report when it is sent again.</summary>
    public Task SentAsync(HarvestLot lot, Guid traderAccountId, IReadOnlyList<HarvestLotCageDispute> answered, CancellationToken cancellationToken)
    {
        var figure = $"{lot.Cages.Count} lồng, {Kg(lot.WeighedKg ?? 0m)} kg";
        var text = answered.Count == 0
            ? $"HTX đã gửi số cân lô {lot.LotCode}: {figure}. Mời bạn xem và đồng ý, hoặc báo lồng cân sai."
            : $"HTX đã trả lời {answered.Count} lồng bạn báo sai ở lô {lot.LotCode} (cân lại {answered.Count(d => d.Answer == CageDisputeAnswer.Reweighed)}, giữ số "
                + $"{answered.Count(d => d.Answer == CageDisputeAnswer.Kept)}). Số cân gửi lại: {figure}. Mời bạn xem và đồng ý, hoặc báo lồng cân sai.";
        return notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingSent, "HTX gửi số cân", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);
    }

    /// <summary>To the Owners and the staff who weigh in the lot's zone: the trader reported cages weighed wrong.</summary>
    public async Task DisputedAsync(HarvestLot lot, Guid zoneId, string traderName, IReadOnlyList<int> cageNumbers, CancellationToken cancellationToken)
    {
        var text = $"Thương lái {traderName} báo {cageNumbers.Count} lồng cân sai ở lô {lot.LotCode}: lồng {string.Join(", ", cageNumbers)}. "
            + "Mời HTX cân lại hoặc giữ số kèm lý do, rồi gửi lại cho thương lái.";
        await notifications.NotifyAsync(
            await WeighersAsync(zoneId, cancellationToken), NotificationTypes.HarvestWeighingDisputed, "Thương lái báo lồng cân sai", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false,
            cancellationToken, lot.Id);
    }

    /// <summary>To the Owners and the staff who weigh in the lot's zone: the trader agreed to the weighing.</summary>
    public async Task AgreedAsync(HarvestLot lot, Guid zoneId, string traderName, decimal agreedKg, CancellationToken cancellationToken) =>
        await notifications.NotifyAsync(
            await WeighersAsync(zoneId, cancellationToken), NotificationTypes.HarvestWeighingAgreed, "Thương lái đồng ý số cân",
            $"Thương lái {traderName} đã đồng ý số cân lô {lot.LotCode}: {Kg(agreedKg)} kg.", RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);

    private Task<IReadOnlyList<Guid>> WeighersAsync(Guid zoneId, CancellationToken cancellationToken) =>
        recipients.GetRecipientsAsync(zoneId, PermissionFunctions.HarvestLots, PermissionAction.Edit, cancellationToken);

    private static string Kg(decimal kg) => kg.ToString("#,##0.###", Vietnamese);
}
