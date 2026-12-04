using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Farming;

/// <summary>
/// A photo of a raft (FARM-04), at most <see cref="Raft.MaxPhotos"/> per raft: each holds one slot of 1 to
/// <see cref="Raft.MaxPhotos"/>, and the database refuses a slot out of range or taken. Removing one deletes the row and
/// the file; the audit log keeps its key (GBR-02).
/// </summary>
public class RaftPhoto() : Photo(PhotoTypeIds.Raft)
{
    public Guid RaftId { get; set; }
    public Raft Raft { get; set; } = null!;
}
