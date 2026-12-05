using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Identity;

namespace OMTS.Infrastructure.Persistence.Configurations.Identity;

internal sealed class CooperativeCertificationConfiguration : IEntityTypeConfiguration<CooperativeCertification>
{
    public void Configure(EntityTypeBuilder<CooperativeCertification> builder)
    {
        // A row of LegalDocuments; Number, Issuer and FileUrl share their columns with the zone licenses.
        builder.Property(x => x.Name).HasMaxLength(Lengths.Name);
        builder.Property(x => x.Number).HasColumnName("Number").HasMaxLength(Lengths.ShortText);
        builder.Property(x => x.Issuer).HasColumnName("Issuer").HasMaxLength(Lengths.Name);
        builder.Property(x => x.FileUrl).HasColumnName("FileUrl").HasMaxLength(Lengths.Url);

        builder.HasOne(x => x.Cooperative).WithMany(c => c.Certifications).HasForeignKey(x => x.CooperativeId);
    }
}
