using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor;

/// <param name="Name">No other job type has it, whatever the letter case (BR-LABOR-12).</param>
/// <param name="HourlyRate">Whole VND, greater than 0.</param>
/// <param name="EffectiveFrom">After the last day of every pay period whose payroll is Finalized.</param>
/// <param name="ShiftRate">Optional: whole VND greater than 0, the pay of one shift from <paramref name="EffectiveFrom"/>.</param>
/// <param name="PlanKind">Optional: Harvest, Nursery or Seeding, the work-day plans whose people are paid as this job type; no other job type In Use may have it.</param>
public sealed record AddJobTypeRequest(string? Name, decimal? HourlyRate, DateOnly? EffectiveFrom, decimal? ShiftRate = null, WorkDayPlanKind? PlanKind = null);

/// <param name="PlanKind">Harvest, Nursery or Seeding; empty makes it a job of no plan kind.</param>
/// <param name="RowVersion">The version of the job type the screen was read from.</param>
public sealed record SetPlanKindRequest(WorkDayPlanKind? PlanKind, string? RowVersion);

/// <param name="HourlyRate">Whole VND, greater than 0.</param>
/// <param name="EffectiveFrom">The date of an existing rate replaces that rate (BR-LABOR-12).</param>
/// <param name="RowVersion">The version of the job type the screen was read from.</param>
public sealed record ChangeRateRequest(decimal? HourlyRate, DateOnly? EffectiveFrom, string? RowVersion);

/// <param name="ShiftRate">Whole VND, greater than 0: the pay of one shift of this job type.</param>
/// <param name="EffectiveFrom">The date of an existing shift rate replaces that rate.</param>
/// <param name="RowVersion">The version of the job type the screen was read from.</param>
public sealed record ChangeShiftRateRequest(decimal? ShiftRate, DateOnly? EffectiveFrom, string? RowVersion);

/// <param name="RowVersion">The version of the job type the screen was read from.</param>
public sealed record RenameJobTypeRequest(string? Name, string? RowVersion);

/// <param name="RowVersion">The version of the job type the screen was read from.</param>
public sealed record JobTypeStatusRequest(string? RowVersion);

public sealed record PayRateView(decimal HourlyRate, DateOnly EffectiveFrom);

public sealed record ShiftRateView(decimal ShiftRate, DateOnly EffectiveFrom);

/// <param name="CurrentRate">The hourly rate effective today; null while every rate has a later date.</param>
/// <param name="OtherRates">The hourly rates of the other dates, the latest first, also those still to come.</param>
/// <param name="CurrentShiftRate">The shift rate effective today; null while there is none yet or every one has a later date.</param>
/// <param name="OtherShiftRates">The shift rates of the other dates, the latest first, also those still to come.</param>
/// <param name="PlanKind">The kind of work-day plan whose people are paid as this job type (Harvest, Nursery, Seeding); null for any other job.</param>
public sealed record JobTypeView(
    Guid Id, string Name, int StatusId, string Status, PayRateView? CurrentRate, IReadOnlyList<PayRateView> OtherRates, string RowVersion,
    ShiftRateView? CurrentShiftRate = null, IReadOnlyList<ShiftRateView>? OtherShiftRates = null, WorkDayPlanKind? PlanKind = null);

/// <summary>A job type to choose on a profile or for work: no rate, as a Zone Manager does not use LABOR-11 (§I.4.4).</summary>
public sealed record JobTypeOption(Guid Id, string Name);

/// <param name="Message">MSG-GEN-05.</param>
/// <param name="MessageCode">The code of <paramref name="Message"/>.</param>
public sealed record JobTypeSaved(JobTypeView JobType, string Message, string MessageCode);
