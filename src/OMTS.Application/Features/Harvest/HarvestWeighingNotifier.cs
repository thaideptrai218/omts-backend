using System.Globalization;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The notices of the weighing sent back and forth between the cooperative and the trader of a sheet (owner decision of 02/12/2026), saved with the change and pushed after it commits. They name the sheet and go to
/// the trader of that sheet only. They carry a ready Vietnamese sentence, as the other Mini App notices, since the SRS has no code for them yet.
/// </summary>
public sealed class HarvestWeighingNotifier(IZoneRecipientQuery recipients, INotificationDispatcher notifications)
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>
    /// To the trader of the sheet: the weighing was completed (sent), and the answers to their latest report when it is sent again. The notice opens the sheet (its related id is the sheet's), as the trader's routes take it.
    /// </summary>
    public Task SentAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, Guid traderAccountId, IReadOnlyList<HarvestLotCageDispute> answered, CancellationToken cancellationToken)
    {
        // No kg: the trader is not shown the cooperative's weighing before recording their own (owner decision of 03/12/2026).
        var figure = $"{sheet.Cages.Count} lồng{DifferenceText(lot)}";
        var text = answered.Count == 0
            ? $"HTX đã gửi số cân phiếu {sheet.Code}: {figure}. Mời bạn xem và đồng ý, hoặc báo lồng cân sai."
            : $"HTX đã trả lời {answered.Count} lồng bạn báo sai ở phiếu {sheet.Code} (cân lại {answered.Count(d => d.Answer == CageDisputeAnswer.Reweighed)}, giữ số "
                + $"{answered.Count(d => d.Answer == CageDisputeAnswer.Kept)}). Số cân gửi lại: {figure}. Mời bạn xem và đồng ý, hoặc báo lồng cân sai.";
        return notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingSent, "HTX gửi số cân", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, sheet.Id);
    }

    /// <summary>To the Owners and the staff who weigh in the lot's zone: the trader reported cages weighed wrong.</summary>
    public async Task DisputedAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, Guid zoneId, string traderName, IReadOnlyList<int> cageNumbers, CancellationToken cancellationToken)
    {
        var text = $"Thương lái {traderName} báo {cageNumbers.Count} lồng cân sai ở phiếu {sheet.Code}: lồng {string.Join(", ", cageNumbers)}. "
            + "Mời HTX cân lại hoặc giữ số kèm lý do, rồi gửi lại cho thương lái.";
        await notifications.NotifyAsync(
            await WeighersAsync(zoneId, cancellationToken), NotificationTypes.HarvestWeighingDisputed, "Thương lái báo lồng cân sai", text, RelatedRecordTypes.HarvestLot, lot.LotCode, false,
            cancellationToken, lot.Id);
    }

    /// <summary>To the Owners and the staff who weigh in the lot's zone: the trader agreed to the weighing of the sheet.</summary>
    public async Task AgreedAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, Guid zoneId, string traderName, decimal agreedKg, CancellationToken cancellationToken) =>
        await notifications.NotifyAsync(
            await WeighersAsync(zoneId, cancellationToken), NotificationTypes.HarvestWeighingAgreed, "Thương lái đồng ý số cân",
            $"Thương lái {traderName} đã đồng ý số cân phiếu {sheet.Code}: {Kg(agreedKg)} kg. Mời Chủ HTX chốt phiếu cân.", RelatedRecordTypes.HarvestLot, lot.LotCode, false, cancellationToken, lot.Id);

    /// <summary>To the trader of the sheet: the Owner closed it, with the reason when closed on the trader's behalf. Opens the sheet.</summary>
    public Task ClosedAsync(HarvestLotWeighingSheet sheet, Guid traderAccountId, decimal weighedKg, CancellationToken cancellationToken)
    {
        var closed = sheet.WeighingCloseReason is { } reason
            ? $"HTX đã chốt hộ phiếu cân {sheet.Code}: {sheet.Cages.Count} lồng, {Kg(weighedKg)} kg. Lý do: {reason}"
            : $"HTX đã chốt phiếu cân {sheet.Code}: {sheet.Cages.Count} lồng, {Kg(weighedKg)} kg.";
        return notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingClosed, "HTX chốt phiếu cân", closed, RelatedRecordTypes.HarvestLot, sheet.Lot.LotCode, false, cancellationToken, sheet.Id);
    }

    /// <summary>To the trader of the sheet: the Owner reopened it. Opens the sheet.</summary>
    public Task ReopenedAsync(HarvestLotWeighingSheet sheet, Guid traderAccountId, string reason, CancellationToken cancellationToken) =>
        notifications.NotifyAsync(
            [traderAccountId], NotificationTypes.HarvestWeighingReopened, "HTX mở lại phiếu cân", $"HTX đã mở lại phiếu cân {sheet.Code} để sửa. Lý do: {reason}",
            RelatedRecordTypes.HarvestLot, sheet.Lot.LotCode, false, cancellationToken, sheet.Id);

    private Task<IReadOnlyList<Guid>> WeighersAsync(Guid zoneId, CancellationToken cancellationToken) =>
        recipients.GetRecipientsAsync(zoneId, PermissionFunctions.HarvestLots, PermissionAction.Edit, cancellationToken);

    /// <summary>
    /// " (thiếu 2 lồng so với lúc thu)" or " (thừa 1 lồng so với lúc thu)": the cages weighed on the lot's one sheet against the cages counted at the harvest, so the trader sees it before agreeing (owner decision of
    /// 02/12/2026); empty when they are the same. A lot with several sheets says nothing here, as the cages of its other sheets are other traders' and the counts are the lot's (<see cref="LotCageCount"/>).
    /// </summary>
    internal static string DifferenceText(HarvestLot lot)
    {
        if (lot.Sheets.Count != 1)
        {
            return string.Empty;
        }

        var difference = LotCageCount.Difference(lot);
        return difference switch
        {
            < 0 => $" (thiếu {-difference} lồng so với lúc thu)",
            > 0 => $" (thừa {difference} lồng so với lúc thu)",
            _ => string.Empty,
        };
    }

    private static string Kg(decimal kg) => kg.ToString("#,##0.###", Vietnamese);
}
