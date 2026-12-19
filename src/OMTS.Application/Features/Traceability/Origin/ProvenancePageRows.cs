using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Traceability.Origin;

/// <summary>The invoice of a QR code as the provenance page reads it (ORIGIN-01.0 step 1): its latest lines, nothing about the customer or the money.</summary>
/// <param name="Lines">By line number; a corrected invoice holds its corrected lines (BR-ORIGIN-05).</param>
public sealed record ProvenanceInvoiceRow(string Code, DateOnly InvoiceDate, bool IsCancelled, IReadOnlyList<ProvenanceInvoiceLineRow> Lines, bool IsReturned = false);

/// <summary>One line of the invoice: the lot and the product sold from it (no kg, no price: BR-ORIGIN-04).</summary>
/// <param name="SheetCode">The weighing sheet the line sells the kg of; null for a line with no sheet.</param>
/// <param name="WeighedAt">When that sheet was weighed: the time the goods went to the trader.</param>
public sealed record ProvenanceInvoiceLineRow(int LineNumber, Guid HarvestLotId, string ProductName, string? SheetCode = null, DateTimeOffset? WeighedAt = null);

/// <summary>A lot of the invoice with what its origin information shows (BR-ORIGIN-03); photo keys are signed by the service.</summary>
/// <param name="HarvestPhotoKeys">The harvest photos, by slot.</param>
/// <param name="RaftPhotoKeys">The current photos of the lot's raft, by slot.</param>
public sealed record ProvenanceLotRow(
    Guid Id,
    string LotCode,
    DateOnly HarvestDate,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? WithdrawnAt,
    string RaftCode,
    decimal? RaftLatitude,
    decimal? RaftLongitude,
    string ZoneName,
    decimal? ZoneLatitude,
    decimal? ZoneLongitude,
    IReadOnlyList<string> HarvestPhotoKeys,
    IReadOnlyList<string> RaftPhotoKeys,
    string? ZoneBoundaryGeoJson = null,
    string? ZoneLocation = null)
{
    public HarvestLotOriginState OriginState => HarvestLot.OriginStateOf(PublishedAt, WithdrawnAt);
}

/// <summary>A seeding session of the lot's cycle on a lane of the lot: its date, the seed item of its seed lot and the supplier's name, never the quantity (BR-ORIGIN-03/04).</summary>
public sealed record ProvenanceSeedingRow(
    Guid LotId, DateOnly SeedingDate, string SeedItemName, string SupplierName, ProvenanceSeedSourceRow? Source = null, int? LaneNumber = null);

/// <summary>The receipt line the seed came in on and the supplier fields the page may show; the page decides which of them are public.</summary>
public sealed record ProvenanceSeedSourceRow(
    string ReceiptCode, int LineNumber, DateOnly ReceivedDate, bool IsOrganization, string? TaxCode, string? Street, string? Ward, string? Province);

/// <summary>What the detail page shows of how a Published lot was farmed; photo keys are signed by the service.</summary>
public sealed record ProvenanceFarmRow(
    Guid LotId,
    decimal? ZoneArea,
    decimal? RaftLengthM,
    decimal? RaftWidthM,
    int RaftLaneCount,
    int LotLaneCount,
    IReadOnlyList<ProvenanceSeedingPhotoRow> Seedings,
    IReadOnlyList<ProvenanceCareRow> Care,
    IReadOnlyList<ProvenanceWater> Water,
    IReadOnlyList<ProvenanceNurseryRow> Nurseries)
{
    public IEnumerable<string> PhotoKeys => Seedings.SelectMany(s => s.PhotoKeys).Concat(Care.SelectMany(c => c.PhotoKeys)).Concat(Nurseries.SelectMany(n => n.PhotoKeys));
}

public sealed record ProvenanceSeedingPhotoRow(DateOnly Date, IReadOnlyList<string> PhotoKeys);

public sealed record ProvenanceCareRow(DateOnly Date, string Type, IReadOnlyList<string> PhotoKeys);

public sealed record ProvenanceNurseryRow(DateOnly StartDate, DateOnly? CompletedOn, IReadOnlyList<string> PhotoKeys, string? Code = null, string? ZoneName = null);
