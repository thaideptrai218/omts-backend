using OMTS.Domain.Common;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Platform;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Labor;

/// <summary>A kind of work, for example harvesting or hanging seed, paid at its own hourly rate and its own shift rate (LABOR-11, BR-LABOR-12).</summary>
public class JobType : AuditableEntity, IHasStatus
{
    public string Name { get; set; } = string.Empty;

    /// <summary>In Use or Discontinued (GBR-01).</summary>
    public int StatusId { get; set; } = StatusIds.Usage.InUse;
    public Status Status { get; set; } = null!;

    /// <summary>
    /// The kind of work-day plan whose people are paid as this job type: Harvest, Nursery or Seeding; null for any other job. At most one job type In Use has each kind, so the
    /// plans of a kind find their job type by this link and not by the name, which can be changed.
    /// </summary>
    public WorkDayPlanKind? PlanKind { get; set; }

    public ICollection<PayRate> Rates { get; set; } = [];

    public ICollection<ShiftRate> ShiftRates { get; set; } = [];
}
