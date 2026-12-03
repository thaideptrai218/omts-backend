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
    private const int MaxNumbersNamed = 10;

    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>To the trader: the weighing was completed (sent), and the answers to their latest report when it is sent again.</summary>
    public Task SentAsync(HarvestLot lot, Guid traderAccountId, IReadOnlyList<HarvestLotCageDispute> answered, CancellationToken cancellationToken)
    {
        // No kg: the trader is not shown the cooperative's weighing before recording their own (decision of 03/12/2026).
        var figure = $"{lot.Cages.Count} lồng{DifferenceText(lot)}";
        var text = answered.Count == 0
            ? $"HTX đã gửi số cân lô {lot.LotCode}: {figure}. Mời bạn xem và đồng ý, hoặc báo lồng cân sai."
            : $"HTX đã trả lời {answered.Count} lồng bạn báo sai ở lô {lot.LotCode} (cân lại {answered.Count(d => d.Answer == CageDisputeAnswer.Reweighed)}, giữ số "
                + $"{answered.Count(d => d.Answer == CageDisputeAnswer.Kept)}). Số cân gửi lại: {figure}. Mời bạn xem và đồng ý, hoặc báo lồng cân sai.";
        return notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingSent, "HTX gửi số cân", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);
    }

    /// <summary>To the Owners: the trader reported cages weighed wrong.</summary>
    public async Task DisputedAsync(HarvestLot lot, string traderName, IReadOnlyList<int> cageNumbers, CancellationToken cancellationToken)
    {
        var text = $"Thương lái {traderName} báo {cageNumbers.Count} lồng cân sai ở lô {lot.LotCode}: lồng {string.Join(", ", cageNumbers)}. "
            + "Mời HTX cân lại hoặc giữ số kèm lý do, rồi gửi lại cho thương lái.";
        await notifications.NotifyAsync(
            await recipients.GetCooperativeOwnersAsync(cancellationToken), NotificationTypes.HarvestWeighingDisputed, "Thương lái báo lồng cân sai", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false,
            cancellationToken, lot.Id);
    }

    /// <summary>To the Owners: the trader agreed to the weighing, which now waits for its closing.</summary>
    public async Task AgreedAsync(HarvestLot lot, string traderName, decimal agreedKg, CancellationToken cancellationToken) =>
        await notifications.NotifyAsync(
            await recipients.GetCooperativeOwnersAsync(cancellationToken), NotificationTypes.HarvestWeighingAgreed, "Thương lái đồng ý số cân",
            $"Thương lái {traderName} đã đồng ý số cân lô {lot.LotCode}: {Kg(agreedKg)} kg. Mời Chủ HTX chốt phiếu cân.", RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);

    /// <summary>To the trader: the Owner closed the weighing, with the reason when it was closed on the trader's behalf.</summary>
    public Task ClosedAsync(HarvestLot lot, Guid traderAccountId, decimal weighedKg, CancellationToken cancellationToken)
    {
        var text = lot.WeighingCloseReason is { } reason
            ? $"HTX đã chốt hộ phiếu cân lô {lot.LotCode}: {lot.Cages.Count} lồng, {Kg(weighedKg)} kg. Lý do: {reason}"
            : $"HTX đã chốt phiếu cân lô {lot.LotCode}: {lot.Cages.Count} lồng, {Kg(weighedKg)} kg.";
        return notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingClosed, "HTX chốt phiếu cân", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);
    }

    /// <summary>To the trader: the Owner reopened a closed weighing.</summary>
    public Task ReopenedAsync(HarvestLot lot, Guid traderAccountId, string reason, CancellationToken cancellationToken) =>
        notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingReopened, "HTX mở lại phiếu cân", $"HTX đã mở lại phiếu cân lô {lot.LotCode} để sửa. Lý do: {reason}",
            RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);

    /// <summary>" (thiếu 2 lồng: 3, 7; thừa 1 lồng: 21 so với lúc thu)", so the trader sees it before agreeing (owner decision of 02/12/2026); empty when the cages are those counted at the harvest.</summary>
    internal static string DifferenceText(HarvestLot lot)
    {
        var (missing, extra) = LotCageSlots.Difference(lot.Cages.Select(c => c.Number), LotCageSlots.Of(lot));
        var parts = new List<string>();
        if (missing.Count > 0)
        {
            parts.Add($"thiếu {missing.Count} lồng: {Numbers(missing)}");
        }

        if (extra.Count > 0)
        {
            parts.Add($"thừa {extra.Count} lồng: {Numbers(extra)}");
        }

        return parts.Count == 0 ? string.Empty : $" ({string.Join("; ", parts)} so với lúc thu)";
    }

    /// <summary>The first numbers of a long list, so the notice of a lot with many cages left out stays short.</summary>
    private static string Numbers(IReadOnlyList<int> numbers) =>
        string.Join(", ", numbers.Take(MaxNumbersNamed)) + (numbers.Count > MaxNumbersNamed ? "…" : string.Empty);

    private static string Kg(decimal kg) => kg.ToString("#,##0.###", Vietnamese);
}
