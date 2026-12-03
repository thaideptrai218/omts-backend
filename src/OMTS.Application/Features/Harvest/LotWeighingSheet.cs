namespace OMTS.Application.Features.Harvest;

/// <summary>
/// The weighing sheet (phiếu cân) of a lot: every cage weighed at the port, the sum per product and the last completed weighing (owner decision of 24/11/2026).
/// </summary>
/// <param name="RowVersion">The version of the lot; send it back to complete the weighing. Weighing or correcting a cage does not change it.</param>
/// <param name="HarvestedCages">The cages counted at the harvest, locked once recorded.</param>
/// <param name="Products">The product lines of the lot with their cages; empty for a lot with no product lines, whose cages have no product.</param>
/// <param name="CagesKg">The sum of every cage weighed.</param>
/// <param name="WeighedKg">The kg of the lot in the last completed weighing; null until the weighing is completed.</param>
/// <param name="NeedsCompleting">
/// The cages differ from the last completed weighing: never completed, or a cage was weighed, corrected or removed since. The lot keeps the kg of the last completed weighing until then.
/// </param>
/// <param name="CanEdit">
/// The caller may weigh now: the lot is not Closed and its weighing is not closed. On the cooperative's sheet: weigh, correct or remove its cages and complete the weighing (the Cooperative
/// Owner only). On the trader's sheet: weigh, correct or remove the trader's own cages.
/// </param>
/// <param name="OrderCodes">The orders (not cancelled) the lot's harvest plan serves; empty for a lot outside a plan.</param>
/// <param name="TraderName">
/// The trader of the lot (the one trader account of those orders), who weighs beside the cooperative and agrees to the weighing (owner decision of 24/11/2026); null when the lot has none (walk-in
/// orders, a lot outside a plan, or orders of several traders): no trader cages and no agreement then.
/// </param>
/// <param name="TraderCages">The trader's cages by number, compared with the cooperative's cage of the same number; the cooperative's cages are the official weighing.</param>
/// <param name="Agreement">The trader's agreement to the weighing the lot has now; null when none, or when a cage of either side changed or the weighing was completed again since.</param>
/// <param name="NeedsAgreement">The lot has a trader who has not agreed to its weighing and the weighing is not closed.</param>
/// <param name="CanAgree">On the trader's sheet only: the weighing is completed, no cage waits for completing again, every cage matches, the trader has not agreed to it yet and the lot is not Closed.</param>
/// <param name="CageSlots">The cages to weigh, Lồng 1 … this number on each side (<see cref="LotCageSlots"/>).</param>
/// <param name="AwaitingRequestCode">
/// A purchase request behind the lot's orders that the Owner has not accepted yet (owner decision of 02/12/2026): the cooperative does not weigh the lot until it is, so its sheet has
/// <c>CanEdit</c> false; null when nothing waits. The trader's own cages are not held back.
/// </param>
/// <param name="Stage">Where the weighing stands between the cooperative and the trader (owner decision of 02/12/2026); null for a lot with no trader.</param>
/// <param name="Round">The number of the trader's latest report of wrong cages; null when none.</param>
/// <param name="Disputes">The cages of that report, by number, with the cooperative's answers once it sent the weighing again.</param>
/// <param name="CanDispute">On the trader's sheet only: the trader may report wrong cages now (the weighing sent and not agreed, the trader finished, and no report waits for the cooperative).</param>
/// <param name="CooperativeKgHidden">
/// On the trader's sheet only (decision of 03/12/2026): the trader has not recorded every cage the cooperative weighed, so the cooperative's kg (of each cage, the totals, the weighed kg and the reports) are null.
/// The cage numbers stay, so the trader sees which are left.
/// </param>
/// <param name="MismatchedCages">The numbers one side has and the other does not, or with another kg; empty for a lot with no trader and while the kg are hidden.</param>
/// <param name="Closure">The closing of the weighing by the Owner: both sides are locked and the lot may be invoiced; null while open.</param>
/// <param name="CanClose">On the cooperative's sheet: the trader agreed, every cage matches and the weighing is not closed.</param>
/// <param name="CanCloseOnBehalf">On the cooperative's sheet: the weighing is completed and not closed, so the Owner may close it for a trader who cannot, with a reason.</param>
/// <param name="CanReopen">On the cooperative's sheet: the weighing is closed and the lot is not Closed; refused when the lot is on an invoice.</param>
public sealed record LotWeighingSheet(
    Guid LotId, string LotCode, int StatusId, string Status, string RowVersion, decimal HarvestedCages, decimal EstimatedKg, IReadOnlyList<LotCageView> Cages,
    IReadOnlyList<LotCageProductTotal> Products, decimal? CagesKg, decimal? WeighedKg, DateTimeOffset? WeighedAt, bool NeedsCompleting, bool CanEdit,
    IReadOnlyList<string> OrderCodes, string? TraderName, IReadOnlyList<LotTraderCageView> TraderCages, decimal TraderCagesKg, LotWeighingAgreement? Agreement, bool NeedsAgreement,
    bool CanAgree, int CageSlots, string? AwaitingRequestCode, LotWeighingStage? Stage, int? Round, IReadOnlyList<LotCageDisputeView> Disputes, bool CanDispute,
    bool CooperativeKgHidden = false, IReadOnlyList<int>? MismatchedCages = null, LotWeighingClosure? Closure = null, bool CanClose = false, bool CanCloseOnBehalf = false, bool CanReopen = false);
