using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Platform;

/// <summary>
/// A photo of a record. Every kind shares one table and is told apart by <see cref="TypeId"/>; each kind has a class and an owner column of its own, so the database still checks that the record exists.
/// A file belongs to one row only: the orphan file clean-up deletes what no row points to.
/// </summary>
public abstract class Photo : AuditableEntity
{
    /// <param name="typeId">The kind of the class, one of <see cref="PhotoTypeIds"/>.</param>
    protected Photo(int typeId) => TypeId = typeId;

    /// <summary>The kind (<see cref="PhotoTypeIds"/>), fixed by the class.</summary>
    public int TypeId { get; private set; }

    /// <summary>An optional name shown with the photo; only the pictures of the introduction page have one (their caption).</summary>
    public string? Name { get; set; }

    /// <summary>Storage key of the file (column <c>Link</c>); never a public link (reads use signed URLs).</summary>
    public string FileKey { get; set; } = string.Empty;

    /// <summary>The slot or the display order within the record.</summary>
    public int SortOrder { get; set; }
}
