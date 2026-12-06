using OMTS.Domain.Entities.Sales;

namespace OMTS.Domain.Entities.Harvest;

/// <summary>
/// One cage of a lot put on the scale at the port (owner decision of 24/11/2026): every harvest trip of an order is weighed cage by cage, and the weighing of the lot is the sum of its cages,
/// per product. Each cage is saved as soon as it is weighed, so nothing is lost when the app closes; completing the weighing gives the lot its weighed kg. A cage can be corrected or removed
/// until the lot is closed, and the lot keeps the kg of its last completed weighing until the weighing is completed again. Stored with the trader's cages (<see cref="WeighedCage"/>).
/// </summary>
public class HarvestLotCage : WeighedCage
{
    /// <summary>The most cages one sheet can hold.</summary>
    public const int MaxCages = 1000;

    public HarvestLotWeighingSheet Sheet { get; set; } = null!;

    /// <summary>The product of the cage, one of the products of the lot's lines; null for a lot with no product lines.</summary>
    public Guid? ProductId { get; set; }
    public Product? Product { get; set; }
}
