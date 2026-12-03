using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Harvest;

/// <summary>A photo of a harvest (HARVEST-01 step 4): each holds one slot of 1 to <see cref="HarvestLot.MaxPhotos"/>, and the database refuses a slot out of range or taken.</summary>
public class HarvestLotPhoto() : Photo(PhotoTypeIds.HarvestLot)
{
    public Guid LotId { get; set; }
    public HarvestLot Lot { get; set; } = null!;
}
