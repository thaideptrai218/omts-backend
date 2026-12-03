using OMTS.Application.Features.WaterQuality.Dtos;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>A line of a running plan that can still take cages (no lot, no lane left out). <paramref name="FitsOrder"/>: its raft farms a product of the order (or the product is not known).</summary>
public sealed record HarvestPlanOpenLine(
    Guid LineId, string RaftCode, HarvestPlanZoneView Zone, HarvestPlanProductView? Product, decimal? ExpectedCageCount, bool FitsOrder, AccountRef? Responsible);

/// <summary>A confirmed or harvesting plan another order can join, with its lines still open; <paramref name="RowVersion"/> is sent back when the order joins.</summary>
public sealed record HarvestPlanOpenPlan(
    Guid Id, string Code, int StatusId, string Status, DateTimeOffset PlannedAt, IReadOnlyList<HarvestPlanOrderView> Orders, IReadOnlyList<HarvestPlanOpenLine> Lines, string RowVersion);

/// <summary>The cages to harvest on top on one line of the plan.</summary>
public sealed record JoinHarvestPlanLine(Guid? LineId, decimal? ExtraCages);

/// <summary>An order joins a running plan: the order, the version of the plan as read, and the extra cages by line (at least one line, each once).</summary>
public sealed record JoinHarvestPlanRequest(Guid? SalesOrderId, string? RowVersion, IReadOnlyList<JoinHarvestPlanLine>? Lines);
