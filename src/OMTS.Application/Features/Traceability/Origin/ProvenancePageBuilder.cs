using OMTS.Application.Common;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Cooperatives;
using OMTS.Application.Features.Purchasing;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Traceability.Origin;

/// <summary>Builds the provenance page from the rows it read (ORIGIN-01.0 steps 2-4, ORIGIN-01.1, ORIGIN-01.2, ORIGIN-01.0.E2). Pure: it reads and writes nothing.</summary>
public static class ProvenancePageBuilder
{
    /// <summary>ORIGIN-01.0.E2: a cancelled invoice shows its code and date, the cooperative block and MSG-ORIGIN-04, without its lots, because the sale did not happen (BR-ORIGIN-05).</summary>
    public static ProvenancePage Cancelled(PublicCooperativePreview cooperative, string language, ProvenanceInvoiceRow invoice)
    {
        var message = UserMessages.ProvenanceInvoiceCancelled(cooperative.PhoneNumber).In(language);
        return new ProvenancePage(
            language, ProvenancePageStatus.Cancelled, message.Text, message.Code, message.Parameters, new ProvenancePageInvoice(invoice.Code, invoice.InvoiceDate), Cooperative(cooperative, language), []);
    }

    /// <summary>
    /// The lots of the invoice that are Published or Withdrawn, in line order, each with the products sold from it on this invoice; Not published lots are left out
    /// (BR-ORIGIN-05). None: MSG-ORIGIN-02. An invoice taken back by a sales return (CLAIM-03) has no lot to show until that return is cancelled: a return takes the whole invoice back.
    /// </summary>
    /// <param name="seedings">The sessions of the Published lots.</param>
    /// <param name="photoUrls">The signed read URL of each photo key of the Published lots.</param>
    public static ProvenancePage Build(
        ProvenanceInvoiceRow invoice,
        IReadOnlyList<ProvenanceLotRow> lots,
        IReadOnlyList<ProvenanceSeedingRow> seedings,
        IReadOnlyDictionary<string, string> photoUrls,
        PublicCooperativePreview cooperative,
        string language,
        IReadOnlyList<ProvenanceFarmRow>? farms = null)
    {
        var farmed = (farms ?? []).ToDictionary(f => f.LotId);
        var byId = lots.ToDictionary(l => l.Id);
        var sessions = seedings.ToLookup(s => s.LotId);
        var listed = (invoice.IsReturned ? [] : invoice.Lines)
            .OrderBy(l => l.LineNumber)
            .GroupBy(l => l.HarvestLotId)
            .Where(g => byId.TryGetValue(g.Key, out var lot) && lot.OriginState != HarvestLotOriginState.NotPublished)
            .Select(g => Lot(byId[g.Key], g.Select(l => l.ProductName).Distinct().ToList(), sessions[g.Key], photoUrls, cooperative, language, farmed.GetValueOrDefault(g.Key), Weighings(g)))
            .ToList();
        var block = Cooperative(cooperative, language);
        var page = new ProvenancePageInvoice(invoice.Code, invoice.InvoiceDate);
        if (listed.Count == 0)
        {
            var none = UserMessages.ProvenanceNoLots(cooperative.PhoneNumber).In(language);
            return new ProvenancePage(language, ProvenancePageStatus.NoLots, none.Text, none.Code, none.Parameters, page, block, []);
        }

        return new ProvenancePage(language, ProvenancePageStatus.Ok, null, null, null, page, block, listed);
    }

    /// <summary>BR-ORIGIN-03: days of farming run from the earliest seeding date of the lot's lanes to its harvest date; null without a session.</summary>
    public static int? DaysOfFarming(DateOnly harvestDate, IEnumerable<DateOnly> seedingDates)
    {
        var dates = seedingDates.ToList();
        return dates.Count == 0 ? null : harvestDate.DayNumber - dates.Min().DayNumber;
    }

    /// <summary>BR-ORIGIN-03: the raft's map location, or the zone's when the raft has none.</summary>
    public static ProvenanceMapPoint? Map(ProvenanceLotRow lot) =>
        lot is { RaftLatitude: { } raftLat, RaftLongitude: { } raftLng } ? new ProvenanceMapPoint(raftLat, raftLng, ProvenanceMapSource.Raft)
        : lot is { ZoneLatitude: { } zoneLat, ZoneLongitude: { } zoneLng } ? new ProvenanceMapPoint(zoneLat, zoneLng, ProvenanceMapSource.Zone)
        : null;

    private static ProvenanceLot Lot(
        ProvenanceLotRow lot, IReadOnlyList<string> products, IEnumerable<ProvenanceSeedingRow> sessions, IReadOnlyDictionary<string, string> photoUrls,
        PublicCooperativePreview cooperative, string language, ProvenanceFarmRow? farm, IReadOnlyList<ProvenanceWeighing> weighings)
    {
        if (lot.OriginState == HarvestLotOriginState.Withdrawn)
        {
            // ORIGIN-01.1: the date and the cooperative phone, without the origin information and never the reason (BR-TRACE-06).
            var withdrawalDate = BusinessClock.ToBusinessDate(lot.WithdrawnAt!.Value);
            var message = UserMessages.ProvenanceLotWithdrawn(cooperative.ShortName ?? cooperative.FullName, lot.LotCode, withdrawalDate, cooperative.PhoneNumber).In(language);
            return new ProvenanceLot(lot.LotCode, products, lot.OriginState, withdrawalDate, message.Text, message.Code, message.Parameters, null);
        }

        // One line per day, seed lot and supplier, with the lanes hung from it.
        var seedings = sessions
            .GroupBy(s => (s.SeedingDate, s.SeedItemName, s.SupplierName, s.Source))
            .Select(g => Seeding(g.Key.SeedingDate, g.Key.SeedItemName, g.Key.SupplierName, g.Key.Source, g.Select(s => s.LaneNumber)))
            .OrderBy(s => s.SeedingDate).ThenBy(s => s.SeedItemName, StringComparer.Ordinal).ThenBy(s => s.SupplierName, StringComparer.Ordinal)
            .ThenBy(s => s.SeedLotCode, StringComparer.Ordinal)
            .ToList();
        var origin = new ProvenanceOrigin(
            lot.HarvestDate,
            lot.RaftCode,
            lot.ZoneName,
            Map(lot),
            seedings,
            DaysOfFarming(lot.HarvestDate, seedings.Select(s => s.SeedingDate)),
            Urls(lot.HarvestPhotoKeys, photoUrls),
            Urls(lot.RaftPhotoKeys, photoUrls),
            farm is null ? null : Farm(farm, photoUrls),
            weighings,
            lot.ZoneBoundaryGeoJson,
            string.IsNullOrWhiteSpace(lot.ZoneLocation) ? null : lot.ZoneLocation.Trim());
        return new ProvenanceLot(lot.LotCode, products, lot.OriginState, null, null, null, null, origin);
    }

    // A tax number or an address of a person is personal data: both are shown for an Organization supplier only.
    private static ProvenanceSeeding Seeding(DateOnly date, string item, string supplier, ProvenanceSeedSourceRow? source, IEnumerable<int?> lanes)
    {
        var numbers = lanes.OfType<int>().Distinct().Order().ToList();
        var organization = source is { IsOrganization: true } ? source : null;
        var address = organization is null ? null : string.Join(", ", new[] { organization.Street, organization.Ward, organization.Province }.Where(p => !string.IsNullOrWhiteSpace(p)));
        return new ProvenanceSeeding(
            date, item, supplier,
            source is null ? null : DocumentCodes.SeedLotCode(source.ReceiptCode, source.LineNumber),
            source?.ReceivedDate,
            string.IsNullOrWhiteSpace(organization?.TaxCode) ? null : organization.TaxCode,
            string.IsNullOrEmpty(address) ? null : address,
            numbers.Count == 0 ? null : numbers);
    }

    // The sheets the invoice sells from, each once: several lines can sell the kg of one sheet.
    private static List<ProvenanceWeighing> Weighings(IEnumerable<ProvenanceInvoiceLineRow> lines) =>
        lines.Where(l => l is { SheetCode: not null, WeighedAt: not null })
            .Select(l => new ProvenanceWeighing(l.SheetCode!, l.WeighedAt!.Value))
            .Distinct()
            .OrderBy(w => w.WeighedAt).ThenBy(w => w.SheetCode, StringComparer.Ordinal)
            .ToList();

    private static ProvenanceFarm Farm(ProvenanceFarmRow farm, IReadOnlyDictionary<string, string> photoUrls) => new(
        farm.ZoneArea, farm.RaftLengthM, farm.RaftWidthM, farm.RaftLaneCount, farm.LotLaneCount,
        farm.Seedings.Select(s => new ProvenanceSeedingPhotos(s.Date, Urls(s.PhotoKeys, photoUrls))).ToList(),
        farm.Care.Select(c => new ProvenanceCare(c.Date, c.Type, Urls(c.PhotoKeys, photoUrls))).ToList(),
        farm.Water,
        farm.Nurseries.Select(n => new ProvenanceNursery(n.StartDate, n.CompletedOn, Urls(n.PhotoKeys, photoUrls), n.Code, n.ZoneName)).ToList());

    private static List<string> Urls(IEnumerable<string> keys, IReadOnlyDictionary<string, string> photoUrls) =>
        keys.Where(photoUrls.ContainsKey).Select(k => photoUrls[k]).ToList();

    // BR-ORIGIN-02: the introduction in the page language, the Vietnamese one when the English one is empty (the preview already falls back).
    public static ProvenanceCooperative Cooperative(PublicCooperativePreview c, string language) => new(
        c.FullName, c.ShortName, c.YearEstablished, c.OfficeAddress, c.PhoneNumber, c.Email, c.Website, c.SocialLink, c.LogoUrl, c.CoverPhotoUrl,
        language == ProvenanceLanguages.English && !string.IsNullOrWhiteSpace(c.IntroductionEn) ? c.IntroductionEn : c.IntroductionVi,
        c.Certifications);
}
