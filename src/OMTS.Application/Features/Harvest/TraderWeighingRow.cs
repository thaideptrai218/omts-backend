namespace OMTS.Application.Features.Harvest;

/// <summary>A weighing sheet of the trader's order, on the trader's list: the sheet to open, the lot it belongs to and where the weighing stands.</summary>
/// <param name="SheetId">The id the trader's routes take (<c>api/me/weighings/{id}</c>).</param>
/// <param name="SheetCode">The lot code and <c>-P{n}</c>.</param>
/// <param name="OrderCode">The order of the sheet (the trader's own).</param>
/// <param name="CustomerName">The trader's name on the order.</param>
/// <param name="OrderCodes">The order as a list of one code (older clients).</param>
/// <param name="ProductName">The product of the lot's line; null for a lot with no product lines.</param>
/// <param name="CageCount">The cages the cooperative weighed on the sheet.</param>
/// <param name="TraderCageCount">The cages the trader weighed on the sheet.</param>
/// <param name="WeighedKg">The cooperative's completed weighing of the sheet; null until it is completed.</param>
/// <param name="Agreed">The trader agreed to the weighing the sheet has now.</param>
/// <param name="NeedsAgreement">Not agreed yet: a sheet of a trader needs the agreement before it is invoiced.</param>
/// <param name="Invoiced">The sheet is on an invoice that stands.</param>
/// <param name="Stage">Where the weighing stands between the cooperative and the trader (owner decision of 02/12/2026).</param>
/// <param name="Closed">The Owner closed the sheet (owner decision of 03/12/2026). <c>CagesKg</c> and <c>WeighedKg</c> are null while the trader has not recorded every cage the cooperative weighed.</param>
public sealed record TraderWeighingRow(
    Guid SheetId, string SheetCode, int SheetNumber, Guid LotId, string LotCode, DateTimeOffset HarvestedAt, string? OrderCode, string? CustomerName, IReadOnlyList<string> OrderCodes, string? ProductName,
    int CageCount, decimal? CagesKg, int TraderCageCount, decimal TraderCagesKg, decimal? WeighedKg, DateTimeOffset? WeighedAt, int StatusId, string Status, bool Agreed, bool NeedsAgreement,
    bool Invoiced, LotWeighingStage Stage, bool Closed);
