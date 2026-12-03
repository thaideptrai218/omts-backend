using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Configurations.Harvest;

internal sealed class HarvestLotCageConfiguration : IEntityTypeConfiguration<HarvestLotCage>
{
    public void Configure(EntityTypeBuilder<HarvestLotCage> builder)
    {
        builder.HasOne(x => x.Lot).WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Sheet).WithMany(s => s.Cages).HasForeignKey(x => x.SheetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.ReferencesAccount(nameof(HarvestLotCage.WeighedByAccountId));
        builder.Property(x => x.Kg).HasPrecision(18, 3);

        // One number per cage of a sheet: two cages weighed at once on a sheet cannot take the same number, the loser takes the next one.
        builder.HasIndex(x => new { x.SheetId, x.Number }).IsUnique();
        builder.HasIndex(x => x.LotId);
        builder.HasIndex(x => x.ProductId);
        builder.HasIndex(x => x.ClientOperationId).IsUnique().HasFilter("[ClientOperationId] IS NOT NULL");
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_HarvestLotCage_Number", "[Number] >= 1");
            t.HasCheckConstraint("CK_HarvestLotCage_Kg", "[Kg] > 0");
        });
    }
}
