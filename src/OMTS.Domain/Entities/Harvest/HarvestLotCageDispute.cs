using OMTS.Domain.Common;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Harvest;

/// <summary>
/// One cage the trader of the lot reported weighed wrong (owner decision of 02/12/2026): the cooperative completes the weighing and so sends it to the trader, who agrees or reports the wrong cages with
/// their own kg and a note; the cooperative weighs each again or keeps its kg with a reason and sends the weighing again, until the trader agrees. The rows of one report share a <see cref="Round"/>.
/// </summary>
public class HarvestLotCageDispute : Entity
{
    public Guid LotId { get; set; }
    public HarvestLot Lot { get; set; } = null!;

    /// <summary>The weighing sheet the report is on; the cage number is a number of that sheet.</summary>
    public Guid SheetId { get; set; }
    public HarvestLotWeighingSheet Sheet { get; set; } = null!;

    /// <summary>The report on the sheet this row belongs to: 1 for the first, then 2, 3 … after each weighing sent again.</summary>
    public int Round { get; set; }

    /// <summary>The cage reported, by its number on the weighing sheet: one the cooperative weighed, or one it has not weighed that the trader did.</summary>
    public int CageNumber { get; set; }

    /// <summary>The cooperative's kg of the cage when the trader reported it; 0 for a cage the cooperative had not weighed (a weighed cage is always above 0).</summary>
    public decimal CooperativeKg { get; set; }

    /// <summary>The kg the trader says the cage has. Above 0, at most 3 decimals.</summary>
    public decimal TraderKg { get; set; }

    public string? TraderNote { get; set; }

    public DateTimeOffset ReportedAt { get; set; }

    /// <summary>The trader account that reported the cage.</summary>
    public Guid ReportedByAccountId { get; set; }

    /// <summary>How the cooperative answered, when it sent the weighing again; null while the report waits for it.</summary>
    public CageDisputeAnswer? Answer { get; set; }

    /// <summary>The cooperative's kg of the cage when it answered (the same as <see cref="CooperativeKg"/> when kept); 0 when the cage is not on its sheet.</summary>
    public decimal? AnswerKg { get; set; }

    /// <summary>The reason a kg was kept, or a cage left or taken off the sheet (required then), or a note to a cage weighed again.</summary>
    public string? AnswerNote { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    public Guid? AnsweredByAccountId { get; set; }
}
