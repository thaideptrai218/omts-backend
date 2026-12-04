using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Platform;

/// <summary>
/// A user group ("Nhóm hàng") of products or of supply items, ordered by <see cref="SortOrder"/>. Both kinds live in one table (Categories), told apart by Kind;
/// a name is unique within its kind, and a group sits only under a parent of its own kind (the typed parent of each kind keeps it so).
/// </summary>
public abstract class Category : AuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public Guid? ParentId { get; set; }
}
