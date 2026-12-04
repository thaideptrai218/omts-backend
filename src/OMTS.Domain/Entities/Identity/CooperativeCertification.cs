using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Identity;

/// <summary>
/// A certification of the cooperative (FARM-01.1), with its number, issuer, expiry date and file; a row of
/// <c>LegalDocuments</c> (<see cref="LegalDocument"/>). Valid, Expiring soon or Expired is worked out from the expiry
/// date (BR-FARM-06), never stored. Removing one deletes the row; the audit log keeps its values (GBR-02).
/// Required by FARM-01.1 on every save, not by the database: a row without an expiry date is always Valid.
/// </summary>
public class CooperativeCertification : LegalDocument
{
    public Guid CooperativeId { get; set; }
    public Cooperative Cooperative { get; set; } = null!;

    public string Name { get; set; } = string.Empty;
    public string? Number { get; set; }
    public string? Issuer { get; set; }

    /// <summary>Storage key of the certificate file (image or PDF).</summary>
    public string? FileUrl { get; set; }
}
