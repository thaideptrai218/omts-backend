using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Harvest;

/// <summary>How the cooperative answered a reported cage: weighed again (<see cref="Kg"/> the new kg) or kept with a reason; <see cref="Kg"/> is 0 for a cage that is not on its sheet.</summary>
public sealed record LotCageDisputeAnswerView(CageDisputeAnswer Kind, decimal? Kg, string? Note, DateTimeOffset AnsweredAt);
