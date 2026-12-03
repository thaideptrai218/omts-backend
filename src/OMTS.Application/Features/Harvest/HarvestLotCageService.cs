using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Farming;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The cages of a weighing sheet (owner decisions of 24/11/2026 and 03/12/2026): every harvest trip is weighed at the port cage by cage into a sheet, each cage saved as soon as it is weighed and numbered by its sheet,
/// then <see cref="HarvestLotWeighingService"/> completes the sheet's weighing from its cages. Weighing, correcting, moving or removing a cage is for a Zone Manager of the lot's zone or the Cooperative Owner
/// (HarvestLots Edit, as the weighing) while the lot is not Closed and the sheet has no invoice; it changes neither the lot's kg nor the ledger until the sheet is completed again. Reading the sheet is Harvests View. A cage is
/// weighed or corrected only once the purchase request behind the sheet's order is accepted (<see cref="HarvestLotRequestGuard"/>); removing one weighed by mistake stays open. A cage moves to another sheet of the
/// lot, taking the next number there, by whoever may weigh the lot while neither sheet is completed, and by the Owner alone once one is; both sheets lose their agreement and need completing again.
/// </summary>
public sealed class HarvestLotCageService(
    HarvestSheetLoader loader,
    IHarvestLotRepository lots,
    LotWeighingSheetBuilder sheets,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string KgField = "Kg";
    public const string ProductField = "Product";
    public const string TargetSheetField = "Target sheet";

    /// <summary>Two cages weighed at the same time on one sheet take the same number; the loser reads the sheet again and takes the next free one.</summary>
    private const int MaxNumberAttempts = 3;

    /// <summary>The reason of the MSG-GEN-09 that refuses a cage move the caller may not make, or between sheets that cannot take it.</summary>
    public const string MoveRefusedReason = "CAGE_MOVE_REFUSED";

    /// <summary>The MSG-GEN-01 field of a cage whose product is not, or no longer, a product of the lot.</summary>
    public static string CageProductField(int number) => $"Cage {number} product";

    /// <summary>The reason code of a cage refused because the sheets of the lot already hold every cage harvested.</summary>
    public const string LotCagesFullReason = "LOT_CAGES_FULL";

    /// <param name="sheetId">The sheet; null for the lot-level route, which acts on the only sheet of the lot.</param>
    public async Task<Result<WeighingSheetView>> SheetAsync(Guid lotId, Guid? sheetId, CancellationToken cancellationToken)
    {
        var loaded = await loader.ForViewAsync(lotId, sheetId, cancellationToken);
        return loaded.IsSuccess ? await ViewAsync(loaded.Value!, cancellationToken) : loaded.Error!;
    }

    /// <summary>
    /// Weighs one cage of the sheet: the number asked for or the lowest not taken on the sheet (<see cref="SheetCageNumbers"/>), the product and the kg. A <c>clientOperationId</c> already saved on the lot answers
    /// the sheet of that cage as it is.
    /// </summary>
    public async Task<Result<WeighingSheetView>> AddAsync(Guid lotId, Guid? sheetId, AddLotCageRequest request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await SheetWeighingMatch.AloneAsync(unitOfWork, lotId, () => AddCoreAsync(lotId, sheetId, request, cancellationToken), cancellationToken);
            }
            catch (DuplicateRecordException) when (attempt < MaxNumberAttempts)
            {
                continue;
            }
            catch (DuplicateRecordException exception)
            {
                throw new ConcurrencyConflictException(exception);
            }
        }
    }

    private async Task<Result<WeighingSheetView>> AddCoreAsync(Guid lotId, Guid? sheetId, AddLotCageRequest request, CancellationToken cancellationToken)
    {
            var editable = await loader.ForEditAsync(lotId, sheetId, weighing: true, cancellationToken);
            if (!editable.IsSuccess)
            {
                return editable.Error!;
            }

            var (lot, sheet) = (editable.Value!.Lot, editable.Value.Sheet);
            if (request.ClientOperationId is { } operation && lot.Sheets.FirstOrDefault(s => s.Cages.Any(c => c.ClientOperationId == operation)) is { } already)
            {
                return await ViewAsync(new LoadedSheet(lot, already), cancellationToken);
            }

            var productId = ProductOf(lot, request.ProductId);
            var check = new FieldCheck();
            ReadCage(lot, productId, request.Kg, check);
            if (!check.IsValid)
            {
                return check.ToError();
            }

            // The cages counted at the harvest are final (owner decision of 03/12/2026): over all its sheets a lot never weighs more cages than it harvested.
            var harvested = (int)Math.Ceiling(lot.CageCount);
            var weighed = lot.Sheets.Sum(s => s.Cages.Count);
            if (weighed >= harvested)
            {
                return new AppError(
                    ErrorKind.Conflict,
                    UserMessages.HarvestRefused($"Lô {lot.LotCode} đã cân đủ {harvested} lồng đã thu. Muốn cân lồng này, hãy xóa hoặc chuyển một lồng đã cân."),
                    new Dictionary<string, object?> { ["reasonCode"] = LotCagesFullReason, ["lotCode"] = lot.LotCode, ["harvestedCages"] = harvested, ["weighedCages"] = weighed });
            }

            var number = SheetCageNumbers.Next(sheet.Cages.Select(c => c.Number), request.Number);
            if (!number.IsSuccess)
            {
                return number.Error!;
            }

            var cage = new HarvestLotCage
            {
                LotId = lot.Id,
                SheetId = sheet.Id,
                Number = number.Value,
                ProductId = productId,
                Kg = request.Kg!.Value,
                WeighedAt = timeProvider.GetUtcNow(),
                WeighedByAccountId = Weigher(),
                ClientOperationId = request.ClientOperationId,
            };
            sheet.Cages.Add(cage);
            lots.AddCage(cage);
            HarvestLotSheetService.ClearAgreement(sheet);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return await ViewAsync(editable.Value, cancellationToken);
    }

    /// <summary>Weighs a cage again, or puts it under another product of the lot (it keeps its number); with <c>moveToSheetId</c> it also moves to that sheet of the lot.</summary>
    public Task<Result<WeighingSheetView>> UpdateAsync(Guid lotId, Guid? sheetId, Guid cageId, UpdateLotCageRequest request, CancellationToken cancellationToken) =>
        SheetWeighingMatch.AloneAsync(unitOfWork, lotId, () => UpdateCoreAsync(lotId, sheetId, cageId, request, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> UpdateCoreAsync(Guid lotId, Guid? sheetId, Guid cageId, UpdateLotCageRequest request, CancellationToken cancellationToken)
    {
        var moving = request.MoveToSheetId is { } target && target != sheetId;
        var correcting = !moving || request.Kg is not null || request.ProductId is not null;
        var editable = await loader.ForEditAsync(lotId, sheetId, weighing: correcting, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var (lot, sheet) = (editable.Value!.Lot, editable.Value.Sheet);
        if (sheet.Cages.FirstOrDefault(c => c.Id == cageId) is not { } cage)
        {
            return AppError.NotFound;
        }

        if (correcting)
        {
            var productId = ProductOf(lot, request.ProductId ?? (moving ? cage.ProductId : null));
            var check = new FieldCheck();
            ReadCage(lot, productId, request.Kg ?? (moving ? cage.Kg : null), check);
            if (!check.IsValid)
            {
                return check.ToError();
            }

            cage.ProductId = productId;
            cage.Kg = request.Kg ?? cage.Kg;
            cage.WeighedAt = timeProvider.GetUtcNow();
            cage.WeighedByAccountId = Weigher();
            HarvestLotSheetService.ClearAgreement(sheet);
        }

        if (moving)
        {
            var refused = await MoveAsync(lot, sheet, cage, request.MoveToSheetId!.Value, cancellationToken);
            if (refused is not null)
            {
                return refused;
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await ViewAsync(editable.Value, cancellationToken);
    }

    /// <summary>Takes a cage off the sheet (weighed by mistake); its number can be weighed again.</summary>
    public Task<Result<WeighingSheetView>> RemoveAsync(Guid lotId, Guid? sheetId, Guid cageId, CancellationToken cancellationToken) =>
        SheetWeighingMatch.AloneAsync(unitOfWork, lotId, () => RemoveCoreAsync(lotId, sheetId, cageId, cancellationToken), cancellationToken);

    private async Task<Result<WeighingSheetView>> RemoveCoreAsync(Guid lotId, Guid? sheetId, Guid cageId, CancellationToken cancellationToken)
    {
        var editable = await loader.ForEditAsync(lotId, sheetId, weighing: false, cancellationToken);
        if (!editable.IsSuccess)
        {
            return editable.Error!;
        }

        var sheet = editable.Value!.Sheet;
        if (sheet.Cages.FirstOrDefault(c => c.Id == cageId) is not { } cage)
        {
            return AppError.NotFound;
        }

        sheet.Cages.Remove(cage);
        lots.RemoveCage(cage);
        HarvestLotSheetService.ClearAgreement(sheet);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await ViewAsync(editable.Value, cancellationToken);
    }

    /// <summary>
    /// Puts the cage on another sheet of the lot under that sheet's next number. 404 when the target is not a sheet of the lot; 409 <see cref="MoveRefusedReason"/> when the target has an invoice, or the weigher
    /// moves a cage of or into a completed sheet (only the Owner does). Both sheets lose their agreement and are changed, so a sheet read before
    /// cannot be completed or agreed as if nothing moved.
    /// </summary>
    private async Task<AppError?> MoveAsync(HarvestLot lot, HarvestLotWeighingSheet source, HarvestLotCage cage, Guid targetId, CancellationToken cancellationToken)
    {
        if (lot.Sheets.FirstOrDefault(s => s.Id == targetId) is not { } target)
        {
            return AppError.NotFound;
        }

        if (await loader.RefusalIfInvoicedAsync(target, cancellationToken) is { } invoiced)
        {
            return invoiced;
        }

        if (SheetWeighingMatch.Locked(target) is { } locked)
        {
            return locked;
        }

        if (MoveRefusal((await loader.CallerAsync(lot, cancellationToken)).IsOwner, source, target) is { } notAllowed)
        {
            return notAllowed;
        }

        if (HarvestLotRequestGuard.EnsureAccepted(lot, target) is { } notAccepted)
        {
            return notAccepted;
        }

        var number = SheetCageNumbers.Next(target.Cages.Select(c => c.Number), null);
        if (!number.IsSuccess)
        {
            return number.Error;
        }

        var (fromNumber, fromSheet) = (cage.Number, source.Code);
        source.Cages.Remove(cage);
        cage.Number = number.Value;
        cage.SheetId = target.Id;
        target.Cages.Add(cage);
        HarvestLotSheetService.ClearAgreement(source);
        HarvestLotSheetService.ClearAgreement(target);
        unitOfWork.MarkChanged(source);
        unitOfWork.MarkChanged(target);
        audit.Record(HarvestLotAudit.Entry(HarvestLotAudit.CageMoved, lot, lot.Raft.ZoneId) with
        {
            After = new { FromSheet = fromSheet, FromCage = fromNumber, ToSheet = target.Code, ToCage = cage.Number, cage.Kg },
        });
        return null;
    }

    /// <summary>409 <see cref="MoveRefusedReason"/> when the caller is not the Owner and one of the two sheets is completed: whoever may weigh the lot moves cages only between sheets not completed yet; null otherwise.</summary>
    internal static AppError? MoveRefusal(bool isOwner, HarvestLotWeighingSheet source, HarvestLotWeighingSheet target)
    {
        if (isOwner || (source.WeighedKg is null && target.WeighedKg is null))
        {
            return null;
        }

        var completed = source.WeighedKg is not null ? source : target;
        return new AppError(
            ErrorKind.Conflict,
            UserMessages.HarvestRefused($"Phiếu cân {completed.Code} đã hoàn tất nên chỉ Chủ HTX chuyển được lồng."),
            new Dictionary<string, object?> { ["reasonCode"] = MoveRefusedReason, ["sheetCode"] = completed.Code });
    }

    /// <summary>
    /// The product of a cage: the one sent, or when none is, the product of the lot's only line. A lot holds one product line since the PM decision of 17/11/2026, so the app sends none; an older lot
    /// with several lines needs it.
    /// </summary>
    private static Guid? ProductOf(HarvestLot lot, Guid? sent) => sent ?? (lot.ProductLines.Count == 1 ? lot.ProductLines.First().ProductId : null);

    /// <summary>MSG-GEN-01 fields of a cage: the kg (above 0, at most 3 decimals) and the product, one of the lot's lines, or none for a lot with no lines.</summary>
    private static void ReadCage(HarvestLot lot, Guid? productId, decimal? kg, FieldCheck check)
    {
        check.Check(InvoiceMoney.IsKg(kg), KgField);
        check.Check(
            lot.ProductLines.Count == 0 ? productId is null : productId is { } id && lot.ProductLines.Any(l => l.ProductId == id),
            ProductField);
    }

    private Guid Weigher() => currentUser.AccountId ?? throw new InvalidOperationException("A cage is weighed by an authenticated caller.");

    private async Task<WeighingSheetView> ViewAsync(LoadedSheet loaded, CancellationToken cancellationToken) =>
        await sheets.BuildAsync(loaded.Lot, loaded.Sheet, await loader.CallerAsync(loaded.Lot, cancellationToken), traderView: false, cancellationToken);
}
