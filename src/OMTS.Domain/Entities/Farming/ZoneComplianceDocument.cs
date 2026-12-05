using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Farming;

/// <summary>
/// ZoneLicense of the SRS (FARM-03): a license of one farming zone with its validity dates and file; a row of
/// <c>LegalDocuments</c> (<see cref="LegalDocument"/>). A newer license can replace it (<see cref="ReplacesDocumentId"/>
/// on the newer one); Not yet effective, Valid, Expiring soon, Expired and Replaced are worked out from the dates and the
/// replacing license (BR-FARM-06), never stored.
/// </summary>
public class ZoneComplianceDocument : LegalDocument
{
    public Guid ZoneId { get; set; }
    public FarmingZone Zone { get; set; } = null!;

    /// <summary>Optional license type code (not in the SRS); null when not given.</summary>
    public string? DocumentType { get; set; }

    public string DocumentNumber { get; set; } = string.Empty;
    public string? Holder { get; set; }
    public string? IssuingAuthority { get; set; }
    public string? LegalScope { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public string? EvidenceFileUrl { get; set; }

    public Guid? ReplacesDocumentId { get; set; }
    public ZoneComplianceDocument? ReplacesDocument { get; set; }
}
