using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Traceability.Origin;

/// <summary>
/// Queues the ZNS message that tells the trader of an invoice with a QR code where the oysters come from. It is read from the provenance page its button opens, so the two never differ;
/// an invoice of several lots shows the first one that is Published, and the page lists them all.
/// </summary>
public sealed class ProvenanceZns(IOptions<ProvenanceZnsOptions> options, ProvenancePageService pages, IZnsOutbox outbox, ILogger<ProvenanceZns> logger)
{
    private const int MaxShortLength = 30;
    private const int MaxLongLength = 200;

    /// <summary>
    /// Call it after the save that made the QR code. Nothing is queued with no template, no QR code, a walk-in customer, no valid phone number or no Published lot. Never throws: the sale
    /// is saved whatever happens here (GFR-06).
    /// </summary>
    public async Task QueueAsync(SalesInvoice invoice)
    {
        var template = options.Value.OriginTemplateId;
        if (string.IsNullOrWhiteSpace(template) || invoice.QrToken is not { } token || invoice.Customer is not { } customer || WorkInvitationZns.ZnsPhone(customer.PhoneNumber) is not { } phone)
        {
            return;
        }

        try
        {
            var page = await pages.GetAsync(token, ProvenanceLanguages.Vietnamese, CancellationToken.None);
            if (page.Value?.Lots.FirstOrDefault(l => l.Origin is not null) is { } lot)
            {
                outbox.Enqueue(new ZnsMessage(phone, template.Trim(), DataOf(customer.Name, lot, token), $"origin{Guid.NewGuid():N}"));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The origin message of invoice {InvoiceCode} could not be queued", invoice.Code);
        }
    }

    internal static Dictionary<string, string> DataOf(string customerName, ProvenanceLot lot, string qrToken)
    {
        var origin = lot.Origin!;
        return new Dictionary<string, string>
        {
            ["customer_name"] = ZnsValues.Text(customerName, MaxShortLength),
            ["lot_code"] = ZnsValues.Text(lot.LotCode, MaxShortLength),
            ["product_name"] = ZnsValues.Text(string.Join(", ", lot.Products), MaxLongLength),
            ["zone_name"] = ZnsValues.Text(origin.ZoneName, MaxLongLength),
            ["raft_code"] = ZnsValues.Text(origin.RaftCode, MaxShortLength),
            ["seed_name"] = ZnsValues.Text(string.Join(", ", origin.Seedings.Select(s => s.SeedItemName).Where(n => n.Length > 0).Distinct()), MaxLongLength),
            ["harvest_date"] = ZnsValues.Date(origin.HarvestDate),
            ["farming_time"] = ZnsValues.Text(origin.Seedings.Count == 0 ? null : FarmingTime(origin.Seedings.Min(s => s.SeedingDate), origin.HarvestDate), MaxShortLength),
            ["water_status"] = WaterStatus(origin.Farm?.Water),
            ["qr_token"] = qrToken,
        };
    }

    /// <summary>"14 tháng 3 ngày", from the earliest seeding date of the lot to its harvest date (BR-ORIGIN-03).</summary>
    internal static string FarmingTime(DateOnly seeded, DateOnly harvested)
    {
        var months = (harvested.Year - seeded.Year) * 12 + harvested.Month - seeded.Month;
        if (seeded.AddMonths(months) > harvested)
        {
            months--;
        }

        var days = harvested.DayNumber - seeded.AddMonths(months).DayNumber;
        return (months, days) switch
        {
            (0, _) => $"{days} ngày",
            (_, 0) => $"{months} tháng",
            _ => $"{months} tháng {days} ngày",
        };
    }

    // The last measurement of the raft before the harvest, as the page lists it (oldest first).
    private static string WaterStatus(IReadOnlyList<ProvenanceWater>? water) => water is not { Count: > 0 }
        ? "Chưa có số đo"
        : water[^1].WithinThreshold ? "Đạt ngưỡng an toàn" : "Ngoài ngưỡng an toàn";
}
