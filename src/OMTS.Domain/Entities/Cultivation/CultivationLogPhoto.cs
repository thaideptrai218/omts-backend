using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Cultivation;

/// <summary>
/// A photo of a cultivation log: each holds one slot of 1 to <see cref="CultivationLog.MaxPhotos"/>, and the database refuses a slot out of
/// range or taken. Removing one deletes the row and the file; the audit log keeps its key (GBR-02).
/// </summary>
public class CultivationLogPhoto() : Photo(PhotoTypeIds.CultivationLog)
{
    public Guid LogId { get; set; }
    public CultivationLog Log { get; set; } = null!;
}
