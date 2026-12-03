using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.Features.Harvest;

/// <summary>
/// What the lot counts about its cages, over every weighing sheet (owner decision of 30/11/2026, kept as a count since the sheets): the cages harvested on the trip and the cages weighed on all its sheets. Fewer or more
/// cages than counted at the harvest are weighed and completed too, and both sides are told (owner decision of 02/12/2026); the lot has no number of its own for a cage.
/// </summary>
public static class LotCageCount
{
    /// <summary>The cages counted at the harvest: a half-full cage is still one cage, so an older lot counted with a half (19.5) counts the next whole number (20).</summary>
    public static int Harvested(HarvestLot lot) => (int)Math.Ceiling(lot.CageCount);

    /// <summary>The cages weighed on every sheet of the lot.</summary>
    public static int Weighed(HarvestLot lot) => lot.Sheets.Sum(s => s.Cages.Count);

    /// <summary>Weighed less harvested: negative when cages are left out, positive when more cages came to the port than were counted.</summary>
    public static int Difference(HarvestLot lot) => Weighed(lot) - Harvested(lot);
}
