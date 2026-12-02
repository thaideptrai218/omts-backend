using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>How the cooperative answered a reported cage: weighed again (<see cref="Kg"/> the new kg) or kept with a reason.</summary>
public sealed record LotCageDisputeAnswerView(CageDisputeAnswer Kind, decimal Kg, string? Note, DateTimeOffset AnsweredAt);
