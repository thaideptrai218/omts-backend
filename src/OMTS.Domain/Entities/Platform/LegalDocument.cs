using OMTS.Domain.Common;

namespace OMTS.Domain.Entities.Platform;

/// <summary>
/// A paper of the cooperative with an expiry date: a certification of the cooperative or a license of a farming zone. Both kinds share one table and are told apart by its <c>OwnerType</c> column; the number, the issuer and the file of each kind share the columns <c>Number</c>, <c>Issuer</c> and <c>FileUrl</c>.
/// </summary>
public abstract class LegalDocument : AuditableEntity, IHasExpiryReminderMarkers
{
    public DateOnly? ExpiryDate { get; set; }

    /// <summary>When the Expiring soon reminder was sent (GFR-03); cleared when the expiry date changes.</summary>
    public DateTimeOffset? ExpiringReminderSentAt { get; set; }

    /// <summary>When the Expired reminder was sent (GFR-03); cleared when the expiry date changes.</summary>
    public DateTimeOffset? ExpiredReminderSentAt { get; set; }
}
