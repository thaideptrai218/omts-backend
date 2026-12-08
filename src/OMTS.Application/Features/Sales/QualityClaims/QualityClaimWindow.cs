using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;

namespace OMTS.Application.Features.Sales.QualityClaims;

/// <summary>
/// How long after a sale the trader can report a quality problem (BR-CLAIM-01). The goods are received at the port on the invoice date; the last day is that date plus the days of the cooperative setting, the whole
/// day included (UTC+7). Only a new claim is refused: a claim already sent goes on, and the Cooperative can still record a sales return (CLAIM-03).
/// </summary>
public static class QualityClaimWindow
{
    public const string ReasonCode = "CLAIM_WINDOW_OVER";

    public static DateOnly LastDay(DateOnly invoiceDate, int days) => invoiceDate.AddDays(days);

    public static AppError Over(string invoiceCode, int days, DateOnly lastDay) => AppError.Conflict(
        UserMessages.WrongStatus($"Sales invoice {invoiceCode}", $"past its {days}-day claim period"),
        new Dictionary<string, object?> { ["reasonCode"] = ReasonCode, ["claimDeadline"] = lastDay });
}
