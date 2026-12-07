using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Harvest;

/// <summary>
/// One cage of a weighing sheet put on a scale at the port: the cooperative's official <see cref="HarvestLotCage"/> or the trader's own <see cref="HarvestLotTraderCage"/>.
/// Both sides live in one table, told apart by <c>Side</c>; the two kinds are siblings, never one inside the other, so the cooperative's cages of a sheet
/// (<see cref="HarvestLotWeighingSheet.Cages"/>) never hold a trader's cage and only they count for kg.
/// </summary>
public abstract class WeighedCage : Entity
{
    public Guid LotId { get; set; }
    public HarvestLot Lot { get; set; } = null!;

    /// <summary>The weighing sheet the cage belongs to; its number is a number of that sheet.</summary>
    public Guid SheetId { get; set; }

    /// <summary>
    /// The cage on the scale of its sheet: 1, 2 … in the order the cages went on the scale; a removed cage frees its number, which the next cage of the sheet takes.
    /// Each side numbers its own cages, and the two sides are compared number by number.
    /// </summary>
    public int Number { get; set; }

    /// <summary>Above 0, at most 3 decimals.</summary>
    public decimal Kg { get; set; }

    /// <summary>When the cage was weighed, or last corrected.</summary>
    public DateTimeOffset WeighedAt { get; set; }

    /// <summary>Who weighed the cage, or last corrected it.</summary>
    public Guid WeighedByAccountId { get; set; }

    /// <summary>Made by the app for the cage, so a cage sent again after a lost answer is not weighed twice; null when the app sent none.</summary>
    public Guid? ClientOperationId { get; set; }
}
