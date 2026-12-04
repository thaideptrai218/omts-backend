using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// A rate of a job type from an effective date, in whole VND: the hourly <see cref="PayRate"/> or the per-shift <see cref="ShiftRate"/>. Both kinds live in one table
/// and follow the same rules: the work of a day is paid at the rate effective on that day, a new rate never rewrites the days before its date, and each job type has
/// at most one rate of a kind per date.
/// </summary>
public abstract class JobTypeRate : AuditableEntity
{
    public Guid JobTypeId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public Guid EnteredByAccountId { get; set; }
}
