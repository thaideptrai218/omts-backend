namespace OMTS.Application.Features.Traceability.Origin;

/// <summary>"Zalo:Zns" section: the approved template that tells a trader the origin of the lot they bought; empty = no message.</summary>
public sealed class ProvenanceZnsOptions
{
    public const string SectionName = "Zalo:Zns";

    /// <summary>
    /// Parameters <c>customer_name</c>, <c>lot_code</c>, <c>product_name</c>, <c>zone_name</c>, <c>raft_code</c>, <c>seed_name</c>, <c>harvest_date</c>, <c>farming_time</c>,
    /// <c>water_status</c> and <c>qr_token</c>, the end of the link of its button.
    /// </summary>
    public string OriginTemplateId { get; set; } = "";
}
