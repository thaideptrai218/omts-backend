using OMTS.Application.Features.Traceability.Origin;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Cooperatives.Landing;

/// <param name="Url">A signed read URL: ask again rather than keeping it.</param>
public sealed record LandingPhotoView(Guid Id, LandingSection Section, string? Caption, string Url);

/// <summary>What the Owner manages: the pictures and the invoice shown as the example of the provenance page.</summary>
public sealed record LandingSettingsView(IReadOnlyList<LandingPhotoView> Photos, string? FeaturedInvoiceCode);

public sealed record SetFeaturedInvoiceRequest(string? InvoiceCode);

public sealed record LandingPublicPhoto(LandingSection Section, string? Caption, string Url);

/// <summary>
/// The public introduction page. Like the provenance page it is a whitelist: no price, stock, customer or internal id.
/// </summary>
/// <param name="FeaturedQrToken">The QR code of the example invoice the Owner chose; null when none is chosen or it was cancelled.</param>
public sealed record LandingPublicView(
    ProvenanceCooperative Cooperative,
    IReadOnlyList<LandingPublicPhoto> Photos,
    IReadOnlyList<ProvenanceProduct> Products,
    string? FeaturedQrToken,
    LandingProfile? Profile = null);

/// <summary>The cooperative's own page (owner decision of 03/12/2026): who represents it, what it does and where it farms. The tax code is not published yet.</summary>
public sealed record LandingProfile(string? LegalRepresentative, IReadOnlyList<string> BusinessLines, IReadOnlyList<LandingZone> Zones);

/// <param name="Area">Hectares, when entered.</param>
public sealed record LandingZone(string Name, decimal? Area, int RaftCount);

/// <summary>Where the provenance page of a typed invoice code is: {site}/origin/{QrToken}.</summary>
public sealed record TraceLookup(string QrToken);
