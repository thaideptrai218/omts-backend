using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Configurations.Harvest;

/// <summary>The trader's cages in <c>HarvestLotCages</c> (see <see cref="WeighedCageConfiguration"/>): their own sheet list, apart from the cooperative's.</summary>
internal sealed class HarvestLotTraderCageConfiguration : IEntityTypeConfiguration<HarvestLotTraderCage>
{
    public void Configure(EntityTypeBuilder<HarvestLotTraderCage> builder)
    {
        builder.HasOne(x => x.Sheet).WithMany(s => s.TraderCages).HasForeignKey(x => x.SheetId).OnDelete(DeleteBehavior.Restrict);
    }
}
