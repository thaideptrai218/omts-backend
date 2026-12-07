using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Configurations.Harvest;

/// <summary>
/// One table for the cages both sides weigh at the port: <c>Side</c> tells the cooperative's official cages (<see cref="HarvestLotCage"/>) from the trader's
/// (<see cref="HarvestLotTraderCage"/>). Each side numbers its own cages of a sheet, so a number is unique per sheet and side; only the cooperative's cages have a product.
/// </summary>
internal sealed class WeighedCageConfiguration : IEntityTypeConfiguration<WeighedCage>
{
    public const string CooperativeSide = "Cooperative";
    public const string TraderSide = "Trader";

    public void Configure(EntityTypeBuilder<WeighedCage> builder)
    {
        builder.ToTable("HarvestLotCages", t =>
        {
            t.HasCheckConstraint("CK_HarvestLotCages_Number", "[Number] >= 1");
            t.HasCheckConstraint("CK_HarvestLotCages_Kg", "[Kg] > 0");
            t.HasCheckConstraint("CK_HarvestLotCages_Side", $"[Side] IN (N'{CooperativeSide}', N'{TraderSide}')");
            t.HasCheckConstraint("CK_HarvestLotCages_TraderProduct", $"[Side] = N'{CooperativeSide}' OR [ProductId] IS NULL");
        });
        builder.HasDiscriminator<string>("Side").HasValue<HarvestLotCage>(CooperativeSide).HasValue<HarvestLotTraderCage>(TraderSide);
        builder.Property<string>("Side").HasMaxLength(12);

        builder.HasOne(x => x.Lot).WithMany().HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
        builder.ReferencesAccount(nameof(WeighedCage.WeighedByAccountId));
        builder.Property(x => x.Kg).HasPrecision(18, 3);

        // One number per cage of a sheet and side: two cages weighed at once on a sheet cannot take the same number, the loser takes the next one.
        builder.HasIndex("SheetId", "Side", "Number").IsUnique();
        builder.HasIndex(x => x.LotId);
        builder.HasIndex(x => x.ClientOperationId).IsUnique().HasFilter("[ClientOperationId] IS NOT NULL");
    }
}
