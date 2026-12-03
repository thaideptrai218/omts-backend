using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Configurations.Harvest;

internal sealed class HarvestLotWeighingSheetConfiguration : IEntityTypeConfiguration<HarvestLotWeighingSheet>
{
    public void Configure(EntityTypeBuilder<HarvestLotWeighingSheet> builder)
    {
        builder.HasOne(x => x.Lot).WithMany(l => l.Sheets).HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.SalesOrder).WithMany().HasForeignKey(x => x.SalesOrderId).OnDelete(DeleteBehavior.Restrict);
        builder.ReferencesAccount(nameof(HarvestLotWeighingSheet.WeighedByAccountId), nameof(HarvestLotWeighingSheet.WeighingAgreedByAccountId), nameof(HarvestLotWeighingSheet.WeighingClosedByAccountId));
        builder.Property(x => x.WeighingCloseReason).HasMaxLength(1000);
        builder.Property(x => x.Code).HasMaxLength(Lengths.LotCode + HarvestLotWeighingSheet.CodeSuffixLength);
        builder.Property(x => x.WeighedKg).HasPrecision(18, 3);
        builder.Property(x => x.WeighingAgreedKg).HasPrecision(18, 3);

        // The number is the lot's next one: two sheets made at once cannot take the same number, the loser takes the next one.
        builder.HasIndex(x => new { x.LotId, x.Number }).IsUnique();
        builder.HasIndex(x => x.Code).IsUnique();
        builder.HasIndex(x => x.SalesOrderId);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_HarvestLotWeighingSheet_Number", "[Number] >= 1");
            t.HasCheckConstraint("CK_HarvestLotWeighingSheet_WeighedKg", "[WeighedKg] IS NULL OR [WeighedKg] > 0");
        });
    }
}
