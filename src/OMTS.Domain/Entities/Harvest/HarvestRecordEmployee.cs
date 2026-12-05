using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Harvest;

/// <summary>
/// An employee who worked on a harvest trip (decision of 12/11/2026; a row of RecordEmployees since 05/12/2026, before HarvestRecordEmployees and HarvestLotCrew). The list is for the record
/// only: no quota per person, no link to orders. One employee may be on the lots of two rafts on the same day.
/// </summary>
public class HarvestRecordEmployee : RecordEmployee
{
    public Guid LotId { get; set; }
    public HarvestLot Lot { get; set; } = null!;
}
