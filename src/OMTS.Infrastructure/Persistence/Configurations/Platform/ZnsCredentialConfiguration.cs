using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Platform;

namespace OMTS.Infrastructure.Persistence.Configurations.Platform;

internal sealed class ZnsCredentialConfiguration : IEntityTypeConfiguration<ZnsCredential>
{
    public void Configure(EntityTypeBuilder<ZnsCredential> builder)
    {
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(20);
        builder.Property(x => x.AccessToken).HasMaxLength(2000);
        builder.Property(x => x.RefreshToken).HasMaxLength(2000);
        builder.Property(x => x.RejectedRefreshTokenHash).HasMaxLength(64);
        builder.Property(x => x.RowVersion).IsRowVersion();
    }
}
