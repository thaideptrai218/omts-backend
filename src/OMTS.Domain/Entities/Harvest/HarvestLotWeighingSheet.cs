using OMTS.Domain.Common;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Domain.Entities.Harvest;

/// <summary>
/// A weighing sheet (phiếu cân) of a harvest lot: the cages weighed at the port for at most one sales order, the cages the trader of that order weighed beside the cooperative, the cages the trader reported wrong and
/// the trader's agreement. A lot holds one or more sheets; the cage numbers, the weighing and the agreement belong to the sheet, and the weighed kg of the lot are the sum of its completed sheets. A sheet without an
/// order is free stock: it has no trader and needs no agreement. The code is the lot code and <c>-P{n}</c>, and never changes.
/// </summary>
public class HarvestLotWeighingSheet : AuditableEntity
{
    /// <summary>The characters a sheet code adds to the lot code: <c>-P</c> and up to four digits.</summary>
    public const int CodeSuffixLength = 6;

    public const int MaxNumber = 9999;

    public Guid LotId { get; set; }
    public HarvestLot Lot { get; set; } = null!;

    /// <summary>1, 2 … in the lot, in the order the sheets were made; never given again after the sheet is deleted.</summary>
    public int Number { get; set; }

    /// <summary>The lot code and <c>-P{Number}</c>, unique in the cooperative.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>The order the sheet is for; null for the sheet of cages weighed for no order yet. Its customer is the trader of the sheet.</summary>
    public Guid? SalesOrderId { get; set; }
    public SalesOrder? SalesOrder { get; set; }

    /// <summary>The kg of the sheet's last completed weighing; null until the weighing is completed.</summary>
    public decimal? WeighedKg { get; set; }

    /// <summary>When the sheet was weighed (typed, or the time of the completion); the latest completion counts.</summary>
    public DateTimeOffset? WeighedAt { get; set; }

    /// <summary>The business date (UTC+7) of <see cref="WeighedAt"/>.</summary>
    public DateOnly? WeighedOn { get; set; }

    /// <summary>Who completed the sheet last.</summary>
    public Guid? WeighedByAccountId { get; set; }

    /// <summary>
    /// When the trader of the sheet agreed to its weighing (owner decision of 24/11/2026); null until then. The agreement holds only for the weighing it was given to: <see cref="WeighingAgreedKg"/> and
    /// <see cref="WeighingAgreedFor"/> must still be the sheet's <see cref="WeighedKg"/> and <see cref="WeighedAt"/> (<see cref="IsWeighingAgreed"/>), so a weighing completed again needs a new agreement.
    /// </summary>
    public DateTimeOffset? WeighingAgreedAt { get; set; }

    /// <summary>The trader account that agreed.</summary>
    public Guid? WeighingAgreedByAccountId { get; set; }

    /// <summary>The weighed kg the trader agreed to.</summary>
    public decimal? WeighingAgreedKg { get; set; }

    /// <summary>The <see cref="WeighedAt"/> of the weighing the trader agreed to.</summary>
    public DateTimeOffset? WeighingAgreedFor { get; set; }

    /// <summary>
    /// When the Cooperative Owner closed the sheet (owner decision of 03/12/2026); null while it is open. A closed sheet is locked on both sides, and a sheet of a trader is invoiced only once closed.
    /// </summary>
    public DateTimeOffset? WeighingClosedAt { get; set; }

    /// <summary>The Owner who closed; null for a sheet closed by the migration from an agreement given before there was a closing.</summary>
    public Guid? WeighingClosedByAccountId { get; set; }

    /// <summary>Why the Owner closed on the trader's behalf; null when the trader agreed.</summary>
    public string? WeighingCloseReason { get; set; }

    public bool IsWeighingClosed => WeighingClosedAt is not null;

    /// <summary>The cages weighed at the port for this sheet, numbered 1, 2 … in the order they went on the scale.</summary>
    public ICollection<HarvestLotCage> Cages { get; set; } = [];

    /// <summary>The cages as the trader of the sheet weighed them beside the cooperative; compared with <see cref="Cages"/>, never counted.</summary>
    public ICollection<HarvestLotTraderCage> TraderCages { get; set; } = [];

    /// <summary>The cages the trader reported weighed wrong, every report kept (owner decision of 02/12/2026).</summary>
    public ICollection<HarvestLotCageDispute> CageDisputes { get; set; } = [];

    /// <summary>The trader agreed to the weighing the sheet has now: the same kg and the same completion.</summary>
    public bool IsWeighingAgreed =>
        WeighingAgreedAt is not null && WeighedKg is { } kg && WeighingAgreedKg == kg && WeighingAgreedFor is { } agreedFor && WeighedAt is { } weighedAt && agreedFor == weighedAt;

    public static string CodeOf(string lotCode, int number) => $"{lotCode}-P{number}";
}
