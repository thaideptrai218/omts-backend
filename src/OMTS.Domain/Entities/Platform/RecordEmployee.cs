using OMTS.Domain.Common;
using OMTS.Domain.Entities.Identity;

namespace OMTS.Domain.Entities.Platform;

/// <summary>
/// An employee who worked on a record: a seeding session, a nursery batch or a harvest lot. The three crews live in one table (RecordEmployees), told apart by
/// RecordType, each kind with its own foreign key to its record; an employee is on a record at most once. The list is for the record only.
/// </summary>
public abstract class RecordEmployee : Entity, IRecordEmployee
{
    public Guid EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
}
