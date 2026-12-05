using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Farming;

namespace OMTS.Infrastructure.Persistence.Configurations.Farming;

internal sealed class ZoneComplianceDocumentConfiguration : IEntityTypeConfiguration<ZoneComplianceDocument>
{
    public void Configure(EntityTypeBuilder<ZoneComplianceDocument> builder)
    {
        // A row of LegalDocuments; the number, the issuing authority and the file share their columns with the certifications of the cooperative.
        builder.Property(x => x.DocumentType).HasMaxLength(Lengths.ShortText);
        builder.Property(x => x.DocumentNumber).HasColumnName("Number").HasMaxLength(Lengths.ShortText);
        builder.Property(x => x.Holder).HasMaxLength(Lengths.Name);
        builder.Property(x => x.IssuingAuthority).HasColumnName("Issuer").HasMaxLength(Lengths.Name);
        builder.Property(x => x.LegalScope).HasMaxLength(Lengths.Reason);
        builder.Property(x => x.EvidenceFileUrl).HasColumnName("FileUrl").HasMaxLength(Lengths.Url);

        // One zone per license (§I ZoneLicense); a zone is never deleted (GBR-01).
        builder.HasOne(x => x.Zone).WithMany(z => z.Licenses).HasForeignKey(x => x.ZoneId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ZoneId);

        builder.HasOne(x => x.ReplacesDocument).WithMany().HasForeignKey(x => x.ReplacesDocumentId);
        // A license is replaced at most once: parallel replaces cannot both succeed (FARM-03).
        builder.HasIndex(x => x.ReplacesDocumentId).IsUnique();
    }
}
