using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Cultivation;

/// <summary>An employee who worked on a seeding session (decision of 17/11/2026): for the record only, like the crew of a harvest lot.</summary>
public class SeedingRecordEmployee : RecordEmployee
{
    public Guid SeedingRecordId { get; set; }
    public SeedingRecord SeedingRecord { get; set; } = null!;
}
