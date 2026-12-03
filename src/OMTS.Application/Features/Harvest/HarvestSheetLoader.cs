using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>A lot with the weighing sheet an operation works on.</summary>
public sealed record LoadedSheet(HarvestLot Lot, HarvestLotWeighingSheet Sheet);

/// <summary>
/// Finds the lot and the weighing sheet the cooperative works on and checks who may: reading a sheet is Harvests View in the lot's zone, weighing and managing is HarvestLots Edit in it while the lot is not Closed
/// (MSG-GEN-09), and nothing changes on a sheet that has an invoice line. The routes that name no sheet (the lot-level routes of before the sheets) act on the only sheet of the lot: a lot with several answers
/// 409 <see cref="SeveralSheetsReason"/> naming them. To weigh a sheet, a purchase request behind its order must be accepted (<see cref="HarvestLotRequestGuard"/>).
/// </summary>
public sealed class HarvestSheetLoader(IHarvestLotRepository lots, HarvestLotViews views, ZoneAccessGuard zoneAccess, IStatusCatalog statusCatalog)
{
    public const string SeveralSheetsReason = "SEVERAL_WEIGHING_SHEETS";
    public const string InvoicedReason = "SHEET_INVOICED";

    /// <summary>The lot with its sheets for reading: Harvests View in the lot's zone.</summary>
    public async Task<Result<HarvestLot>> ViewableLotAsync(Guid lotId, CancellationToken cancellationToken)
    {
        var lot = await lots.GetAsync(lotId, cancellationToken);
        if (lot is null)
        {
            return AppError.NotFound;
        }

        return await zoneAccess.AllowsAsync(PermissionFunctions.Harvests, PermissionAction.View, lot.Raft.ZoneId, cancellationToken) ? lot : AppError.Forbidden;
    }

    /// <summary>The sheet and its lot for reading: Harvests View in the lot's zone.</summary>
    public async Task<Result<LoadedSheet>> ForViewAsync(Guid lotId, Guid? sheetId, CancellationToken cancellationToken)
    {
        var lot = await ViewableLotAsync(lotId, cancellationToken);
        return lot.IsSuccess ? SheetOf(lot.Value!, sheetId) : lot.Error!;
    }

    /// <summary>
    /// The lot tracked with the sheet for changing it: the caller may weigh the lot (HarvestLots Edit on its zone), the lot is not Closed (MSG-GEN-09) and the sheet is not invoiced (409 <see cref="InvoicedReason"/>,
    /// unless <paramref name="allowInvoiced"/>); to weigh or correct a cage (<paramref name="weighing"/>), a purchase request behind the sheet's order is accepted (409 <see cref="HarvestLotRequestGuard.ReasonCode"/>).
    /// </summary>
    public async Task<Result<LoadedSheet>> ForEditAsync(Guid lotId, Guid? sheetId, bool weighing, CancellationToken cancellationToken, bool allowInvoiced = false, bool allowClosed = false)
    {
        var lot = await EditableLotAsync(lotId, cancellationToken);
        if (!lot.IsSuccess)
        {
            return lot.Error!;
        }

        var found = SheetOf(lot.Value!, sheetId);
        if (!found.IsSuccess)
        {
            return found;
        }

        var sheet = found.Value!.Sheet;
        if (!allowInvoiced && await RefusalIfInvoicedAsync(sheet, cancellationToken) is { } invoiced)
        {
            return invoiced;
        }

        // Nothing changes on a closed sheet until the Owner reopens it (409 WEIGHING_LOCKED).
        if (!allowClosed && SheetWeighingMatch.Locked(sheet) is { } locked)
        {
            return locked;
        }

        if (weighing && HarvestLotRequestGuard.EnsureAccepted(lot.Value!, sheet) is { } notAccepted)
        {
            return notAccepted;
        }

        return found;
    }

    /// <summary>The lot tracked for managing its sheets: the caller may weigh it (HarvestLots Edit on its zone) and it is not Closed (MSG-GEN-09).</summary>
    public async Task<Result<HarvestLot>> EditableLotAsync(Guid lotId, CancellationToken cancellationToken)
    {
        var lot = await lots.GetForEditAsync(lotId, cancellationToken);
        if (lot is null)
        {
            return AppError.NotFound;
        }

        if (!await zoneAccess.AllowsAsync(PermissionFunctions.HarvestLots, PermissionAction.Edit, lot.Raft.ZoneId, cancellationToken))
        {
            return AppError.Forbidden;
        }

        if (lot.StatusId is not (StatusIds.HarvestLot.AwaitingWeighing or StatusIds.HarvestLot.Open or StatusIds.HarvestLot.Reopened))
        {
            return AppError.Conflict(UserMessages.WrongStatus($"Harvest lot {lot.LotCode}", statusCatalog.DisplayNameOf(lot.StatusId)));
        }

        return lot;
    }

    /// <summary>What the caller may do on the sheets of the lot: weigh it, and whether they are the Cooperative Owner.</summary>
    public async Task<SheetCaller> CallerAsync(HarvestLot lot, CancellationToken cancellationToken)
    {
        var access = await views.AccessAsync(cancellationToken);
        return new SheetCaller(HarvestLotViews.MayWeigh(access, lot, lot.Raft.ZoneId), access?.IsCooperativeOwner == true);
    }

    /// <summary>409 <see cref="InvoicedReason"/> when the sheet has an invoice line that stands: nothing changes on it.</summary>
    public async Task<AppError?> RefusalIfInvoicedAsync(HarvestLotWeighingSheet sheet, CancellationToken cancellationToken) =>
        (await lots.InvoicedSheetIdsAsync([sheet.Id], cancellationToken)).Contains(sheet.Id) ? Invoiced(sheet) : null;

    public static AppError Invoiced(HarvestLotWeighingSheet sheet) => new(
        ErrorKind.Conflict,
        UserMessages.HarvestRefused($"Phiếu cân {sheet.Code} đã có hóa đơn nên không thay đổi được nữa."),
        new Dictionary<string, object?> { ["reasonCode"] = InvoicedReason, ["sheetCode"] = sheet.Code });

    /// <summary>The sheet asked for, or the only sheet of the lot when none is named; a lot with several sheets answers 409 <see cref="SeveralSheetsReason"/>.</summary>
    private static Result<LoadedSheet> SheetOf(HarvestLot lot, Guid? sheetId)
    {
        if (sheetId is { } id)
        {
            return lot.Sheets.FirstOrDefault(s => s.Id == id) is { } named ? new LoadedSheet(lot, named) : AppError.NotFound;
        }

        return lot.Sheets.Count switch
        {
            1 => new LoadedSheet(lot, lot.Sheets.First()),
            0 => AppError.NotFound,
            _ => new AppError(
                ErrorKind.Conflict,
                UserMessages.HarvestRefused($"Lô {lot.LotCode} có {lot.Sheets.Count} phiếu cân ({string.Join(", ", lot.Sheets.OrderBy(s => s.Number).Select(s => s.Code))}). Hãy chọn phiếu cần cân."),
                new Dictionary<string, object?>
                {
                    ["reasonCode"] = SeveralSheetsReason, ["lotCode"] = lot.LotCode, ["sheetCodes"] = lot.Sheets.OrderBy(s => s.Number).Select(s => s.Code).ToList(),
                }),
        };
    }
}
