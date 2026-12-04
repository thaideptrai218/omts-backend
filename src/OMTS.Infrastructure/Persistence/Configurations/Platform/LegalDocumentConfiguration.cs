using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Platform;

namespace OMTS.Infrastructure.Persistence.Configurations.Platform;

/// <summary>
/// One table for the papers with an expiry date: the certifications of the cooperative and the licenses of the zones. The owner and the columns of each kind are in the configuration of its class.
/// </summary>
internal sealed class LegalDocumentConfiguration : IEntityTypeConfiguration<LegalDocument>
{
    public const string Table = "LegalDocuments";
    public const string OwnerType = "OwnerType";
    public const string Cooperative = "Cooperative";
    public const string Zone = "Zone";

    public void Configure(EntityTypeBuilder<LegalDocument> builder)
    {
        builder.ToTable(Table, t =>
        {
            // A certification belongs to the cooperative and has a name; a license belongs to a zone and has a number. The license columns stay empty on a certification, so a replace link never points from or to one.
            t.HasCheckConstraint("CK_LegalDocuments_Owner",
                $"([{OwnerType}] = N'{Cooperative}' AND [CooperativeId] IS NOT NULL AND [ZoneId] IS NULL AND [Name] IS NOT NULL"
                + " AND [DocumentType] IS NULL AND [Holder] IS NULL AND [LegalScope] IS NULL AND [EffectiveDate] IS NULL AND [ReplacesDocumentId] IS NULL)"
                + $" OR ([{OwnerType}] = N'{Zone}' AND [ZoneId] IS NOT NULL AND [CooperativeId] IS NULL AND [Name] IS NULL AND [Number] IS NOT NULL)");
        });

        builder.HasDiscriminator<string>(OwnerType)
            .HasValue<CooperativeCertification>(Cooperative)
            .HasValue<ZoneComplianceDocument>(Zone);
        builder.Property<string>(OwnerType).HasMaxLength(20);

        // The daily reminder job reads by expiry date.
        builder.HasIndex(x => x.ExpiryDate);
    }
}
