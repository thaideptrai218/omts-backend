using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor;

/// <summary>
/// How the job types made before <see cref="OMTS.Domain.Entities.Labor.JobType.PlanKind"/> existed get their kind: by the three names the plans used to find them by, whatever the letter case. The migration that adds the
/// column builds its statements from here, so what is tested is what runs; nothing else reads a job type by its name.
/// </summary>
public static class JobTypePlanKindBackfill
{
    /// <summary>The legacy name of the job type of each kind.</summary>
    public static IReadOnlyDictionary<WorkDayPlanKind, string> Names { get; } = new Dictionary<WorkDayPlanKind, string>
    {
        [WorkDayPlanKind.Harvest] = "Thu hoạch",
        [WorkDayPlanKind.Nursery] = "Ươm",
        [WorkDayPlanKind.Seeding] = "Treo giống",
    };

    /// <summary>The kind a job type of this name gets; null for any other name.</summary>
    public static WorkDayPlanKind? KindOf(string? jobName) =>
        Names.Where(n => string.Equals(n.Value, jobName?.Trim(), StringComparison.OrdinalIgnoreCase)).Select(n => (WorkDayPlanKind?)n.Key).FirstOrDefault();

    /// <summary>The statements that give each job type its kind by its name (letter case ignored, accents kept), then every field plan the job type In Use of its kind.</summary>
    public static IReadOnlyList<string> Statements() =>
    [
        .. Names.Select(n =>
            $"UPDATE JobTypes SET PlanKind = '{n.Key}' WHERE PlanKind IS NULL AND Name COLLATE Latin1_General_100_CI_AS = N'{n.Value}' COLLATE Latin1_General_100_CI_AS"),
        // The plan of a purchase request is left out: it is told apart from the older staffing plan of a request by having no job type.
        "UPDATE p SET JobTypeId = j.Id FROM WorkDayPlans p JOIN JobTypes j ON j.PlanKind = p.Kind AND j.StatusId = 101 "
        + "WHERE p.JobTypeId IS NULL AND p.Kind <> 'Other' AND p.PurchaseRequestId IS NULL",
    ];
}
