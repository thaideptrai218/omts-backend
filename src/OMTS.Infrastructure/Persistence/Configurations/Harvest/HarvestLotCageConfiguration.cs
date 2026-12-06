using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Configurations.Harvest;

/// <summary>The cooperative's cages in <c>HarvestLotCages</c> (see <see cref="WeighedCageConfiguration"/>): their sheet list and their product.</summary>
internal sealed class HarvestLotCageConfiguration : IEntityTypeConfiguration<HarvestLotCage>
{
    public void Configure(EntityTypeBuilder<HarvestLotCage> builder)
    {
        builder.HasOne(x => x.Sheet).WithMany(s => s.Cages).HasForeignKey(x => x.SheetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ProductId);
    }
}
