namespace OMTS.Application.Features.Harvest;

/// <summary>
/// One weighing sheet (phiếu cân) of a lot as the cooperative and the trader of the sheet both see it (owner decisions of 24/11/2026 and 03/12/2026): the cooperative's cages, the official weighing, beside the
/// trader's own cages, compared cage number by cage number, and the trader's agreement to the completed weighing. The sheet is for at most one sales order; its customer is the trader.
/// </summary>
/// <param name="SheetId">The sheet; the id the sheet routes take.</param>
/// <param name="SheetNumber">1, 2 … in the lot.</param>
/// <param name="SheetCode">The lot code and <c>-P{n}</c>: small text for links and invoices; people are named by <c>CustomerName</c>.</param>
/// <param name="SalesOrderId">The order of the sheet; null for the sheet without an order (free stock, no trader, no agreement).</param>
/// <param name="OrderCode">The code of that order.</param>
/// <param name="CustomerCode">The code of the customer of that order; null when there is none (no order, or a walk-in buyer).</param>
/// <param name="CustomerName">The name of that customer.</param>
/// <param name="Invoiced">The sheet is on an invoice that stands: nothing on it changes any more.</param>
/// <param name="Completed">The sheet was completed at least once, so it holds kg of the lot; only the Owner moves its cages.</param>
/// <param name="CanChangeOrder">The caller may set, change or remove the sheet's order or delete it: the Cooperative Owner, on a sheet not invoiced of a lot not Closed.</param>
/// <param name="CanMoveCages">The caller may move a cage of this sheet to another sheet of the lot: the sheet is not invoiced, the lot not Closed, and the caller weighs the lot while the sheet is not completed, or is the Owner.</param>
/// <param name="LotId">The lot of the sheet.</param>
/// <param name="RowVersion">The version of the sheet; send it back to complete the weighing, change the order, agree or report cages. Weighing or correcting a cage does not change it.</param>
/// <param name="HarvestedCages">The cages counted at the harvest for the whole lot, locked once recorded.</param>
/// <param name="Products">The product lines of the lot with the cages of this sheet; empty for a lot with no product lines, whose cages have no product.</param>
/// <param name="CagesKg">The sum of every cage weighed on this sheet.</param>
/// <param name="WeighedKg">The kg of this sheet in its last completed weighing; null until the weighing is completed.</param>
/// <param name="NeedsCompleting">The cages differ from the last completed weighing: never completed, or a cage was weighed, corrected, moved or removed since. The sheet keeps the kg of the last completed weighing until then.</param>
/// <param name="CanEdit">
/// The caller may weigh now, and the lot is not Closed. On the cooperative's sheet: weigh, correct or remove its cages and complete the weighing (a Zone Manager of the lot's zone or the Cooperative Owner). On the
/// trader's sheet: weigh, correct or remove the trader's own cages.
/// </param>
/// <param name="OrderCodes">The order of the sheet as a list of zero or one code (older clients).</param>
/// <param name="TraderName">The trader of the sheet (the customer of its order, who has an account); null when it has none: no trader cages and no agreement then.</param>
/// <param name="TraderCages">The trader's cages by number, compared with the cooperative's cage of the same number; the cooperative's cages are the official weighing.</param>
/// <param name="Agreement">The trader's agreement to the weighing the sheet has now; null when none, or when the weighing was completed again with another figure since.</param>
/// <param name="NeedsAgreement">The sheet has a trader and no agreement to its weighing now: it cannot be invoiced yet.</param>
/// <param name="CanAgree">On the trader's sheet only: the weighing is completed, no cage waits for completing again, the trader has not agreed to it yet and the lot is not Closed.</param>
/// <param name="CageSlots">Deprecated: the cages counted at the harvest for the lot, a count and no longer the cages a sheet may hold (older clients only).</param>
/// <param name="AwaitingRequestCode">A purchase request behind the sheet's order that the Owner has not accepted yet (owner decision of 02/12/2026): the cooperative does not weigh the sheet until it is, so its sheet has <c>CanEdit</c> false; null when nothing waits. The trader's own cages are not held back.</param>
/// <param name="Stage">Where the weighing stands between the cooperative and the trader (owner decision of 02/12/2026); null for a sheet with no trader.</param>
/// <param name="Round">The number of the trader's latest report of wrong cages; null when none.</param>
/// <param name="Disputes">The cages of that report, by number, with the cooperative's answers once it sent the weighing again.</param>
/// <param name="CanDispute">On the trader's sheet only: the trader may report wrong cages now (as <c>CanAgree</c>, and no report waits for the cooperative).</param>
/// <param name="OrderKg">The kg the sheet's order asks for of the products the lot holds (quantity times the kg of the unit); null for a sheet without an order.</param>
/// <param name="WeighedByName">Who completed the sheet's weighing last; null until it is completed.</param>
/// <param name="CooperativeKgHidden">On the trader's sheet while the trader has not recorded every cage the cooperative weighed (owner decision of 03/12/2026): <c>Cages[].Kg</c>, <c>CagesKg</c>, <c>WeighedKg</c>, the product totals in kg and the cooperative's kg of the reports are null.</param>
/// <param name="MismatchedCages">The cage numbers the two sides do not agree on (missing on a side, or another kg); empty for a sheet with no trader. While the kg are hidden, only the cooperative's numbers the trader has no kg for.</param>
/// <param name="Closure">The Owner closed the sheet: it is locked on both sides, and only then invoiced; null while it is open.</param>
/// <param name="CanClose">The Owner may close: completed, every cage matches and the trader agreed.</param>
/// <param name="CanCloseOnBehalf">The Owner may close on the trader's behalf, with a reason: completed.</param>
/// <param name="CanReopen">The Owner may reopen the closed sheet, with a reason.</param>
public sealed record WeighingSheetView(
    Guid SheetId, int SheetNumber, string SheetCode, Guid? SalesOrderId, string? OrderCode, string? CustomerCode, string? CustomerName, bool Invoiced, bool Completed, bool CanChangeOrder, bool CanMoveCages,
    Guid LotId, string LotCode, int StatusId, string Status, string RowVersion, decimal HarvestedCages, decimal EstimatedKg, IReadOnlyList<LotCageView> Cages,
    IReadOnlyList<LotCageProductTotal> Products, decimal? CagesKg, decimal? WeighedKg, DateTimeOffset? WeighedAt, bool NeedsCompleting, bool CanEdit,
    IReadOnlyList<string> OrderCodes, string? TraderName, IReadOnlyList<LotTraderCageView> TraderCages, decimal TraderCagesKg, LotWeighingAgreement? Agreement, bool NeedsAgreement,
    bool CanAgree, int CageSlots, string? AwaitingRequestCode, LotWeighingStage? Stage, int? Round, IReadOnlyList<LotCageDisputeView> Disputes, bool CanDispute,
    decimal? OrderKg, string? WeighedByName, bool CooperativeKgHidden, IReadOnlyList<int> MismatchedCages, WeighingSheetClosure? Closure, bool CanClose, bool CanCloseOnBehalf, bool CanReopen);

/// <summary>One sheet in the list of a lot's sheets: who it is for, how many cages and kg, and where it stands.</summary>
/// <param name="CageCount">The cages weighed on the sheet by the cooperative.</param>
/// <param name="CagesKg">The sum of those cages.</param>
/// <param name="TraderCageCount">The cages the trader weighed.</param>
/// <param name="WeighedKg">The kg of the sheet's last completed weighing; null until completed.</param>
/// <param name="Stage">Null for a sheet with no trader.</param>
/// <param name="OrderKg">As on <see cref="WeighingSheetView"/>.</param>
/// <param name="WeighedByName">As on <see cref="WeighingSheetView"/>.</param>
public sealed record WeighingSheetRow(
    Guid SheetId, int Number, string Code, Guid? SalesOrderId, string? OrderCode, string? CustomerCode, string? CustomerName, int CageCount, decimal CagesKg, int TraderCageCount,
    decimal? WeighedKg, DateTimeOffset? WeighedAt, bool NeedsCompleting, bool Completed, bool Agreed, bool NeedsAgreement, bool Invoiced, LotWeighingStage? Stage, string RowVersion, decimal? OrderKg, string? WeighedByName, bool Closed);

/// <summary>The sheets of a lot with the counts of the lot: harvested cages against cages weighed over every sheet, and the kg of the lot.</summary>
/// <param name="HarvestedCages">The cages counted at the harvest (whole cages).</param>
/// <param name="WeighedCages">The cages weighed on every sheet.</param>
/// <param name="CagesDifference">Weighed less harvested: below 0 cages are left out, above 0 more cages came than were counted.</param>
/// <param name="CagesKg">The sum of every cage of every sheet.</param>
/// <param name="WeighedKg">The kg of the lot: the sum of its completed sheets; null until one is completed.</param>
/// <param name="CanCreateOrderSheet">The caller is the Cooperative Owner and the lot is not Closed.</param>
/// <param name="CanWeigh">The caller may weigh the lot (and so make or use its sheet without an order).</param>
public sealed record LotWeighingSummary(
    Guid LotId, string LotCode, int StatusId, string Status, int HarvestedCages, int WeighedCages, int CagesDifference, decimal CagesKg, decimal? WeighedKg, bool CanCreateOrderSheet, bool CanWeigh,
    IReadOnlyList<WeighingSheetRow> Sheets);

/// <summary>Answer of completing a sheet's weighing: the lot with its new figures, and the sheet.</summary>
public sealed record WeighingSheetWeighed(HarvestLotView Lot, WeighingSheetView Sheet, string Message, string MessageCode);
