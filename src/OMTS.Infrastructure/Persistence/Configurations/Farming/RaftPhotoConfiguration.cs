using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Farming;

namespace OMTS.Infrastructure.Persistence.Configurations.Farming;

internal sealed class RaftPhotoConfiguration : IEntityTypeConfiguration<RaftPhoto>
{
    public void Configure(EntityTypeBuilder<RaftPhoto> builder)
    {
        builder.HasOne(x => x.Raft).WithMany(r => r.Photos).HasForeignKey(x => x.RaftId);

        // One file per slot (the allowed slots are checked on the table): parallel uploads can never leave more than the maximum.
        builder.HasIndex(x => new { x.RaftId, x.SortOrder }).IsUnique();
    }
}
