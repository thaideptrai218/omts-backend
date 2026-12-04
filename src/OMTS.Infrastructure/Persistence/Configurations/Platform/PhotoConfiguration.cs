using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Platform;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Entities.Sales;
using OMTS.Infrastructure.Persistence.Seed;

namespace OMTS.Infrastructure.Persistence.Configurations.Platform;

/// <summary>
/// One table for every kind of photo. A kind's owner column and slot index are in the configuration of its class; SQL Server filters each slot index to the rows of its kind, the others hold no owner there.
/// </summary>
internal sealed class PhotoConfiguration : IEntityTypeConfiguration<Photo>
{
    /// <summary>The kinds kept in numbered slots and the highest slot of each; input items, products and the introduction page only order theirs.</summary>
    private static readonly (int MaxSlot, int[] TypeIds)[] Slots =
    [
        (Raft.MaxPhotos, [PhotoTypeIds.Raft]),
        (LaneIncident.MaxPhotos, [PhotoTypeIds.LaneIncident]),
        (NurseryBatch.MaxPhotos, [PhotoTypeIds.NurseryStart, PhotoTypeIds.NurseryCompletion]),
        (SeedingRecord.MaxPhotos, [PhotoTypeIds.Seeding]),
        (CultivationCycle.MaxPlanPhotos, [PhotoTypeIds.CyclePlan]),
        (CultivationLog.MaxPhotos, [PhotoTypeIds.CultivationLog]),
        (HarvestLot.MaxPhotos, [PhotoTypeIds.HarvestLot]),
        (QualityClaim.MaxPhotos, [PhotoTypeIds.QualityClaim]),
    ];

    /// <summary>The owner column of each kind; the pictures of the introduction page belong to no record but to a section.</summary>
    private static readonly (string Column, int[] TypeIds)[] Owners =
    [
        ("RaftId", [PhotoTypeIds.Raft]),
        ("LaneIncidentId", [PhotoTypeIds.LaneIncident]),
        ("NurseryBatchId", [PhotoTypeIds.NurseryStart, PhotoTypeIds.NurseryCompletion]),
        ("SeedingRecordId", [PhotoTypeIds.Seeding]),
        ("CultivationCycleId", [PhotoTypeIds.CyclePlan]),
        ("CultivationLogId", [PhotoTypeIds.CultivationLog]),
        ("HarvestLotId", [PhotoTypeIds.HarvestLot]),
        ("QualityClaimId", [PhotoTypeIds.QualityClaim]),
        ("InputItemId", [PhotoTypeIds.InputItem]),
        ("ProductId", [PhotoTypeIds.Product]),
        ("Section", [PhotoTypeIds.Landing]),
    ];

    public void Configure(EntityTypeBuilder<Photo> builder)
    {
        builder.ToTable("Photos", t =>
        {
            // Each kind fills its own owner column and no other.
            t.HasCheckConstraint("CK_Photos_Owner", string.Join(" AND ", Owners.Select(o =>
                $"(([TypeId] IN ({string.Join(", ", o.TypeIds)}) AND [{o.Column}] IS NOT NULL) OR ([TypeId] NOT IN ({string.Join(", ", o.TypeIds)}) AND [{o.Column}] IS NULL))")));

            // Only the allowed slots; with the slot index of the kind no save can leave more than the maximum on a record.
            t.HasCheckConstraint("CK_Photos_SortOrder", string.Join(" AND ", Slots.Select(s =>
                $"([TypeId] NOT IN ({string.Join(", ", s.TypeIds)}) OR [SortOrder] BETWEEN 1 AND {s.MaxSlot})")));
        });

        builder.HasDiscriminator(x => x.TypeId)
            .HasValue<RaftPhoto>(PhotoTypeIds.Raft)
            .HasValue<LaneIncidentPhoto>(PhotoTypeIds.LaneIncident)
            .HasValue<NurseryStartPhoto>(PhotoTypeIds.NurseryStart)
            .HasValue<NurseryCompletionPhoto>(PhotoTypeIds.NurseryCompletion)
            .HasValue<SeedingRecordPhoto>(PhotoTypeIds.Seeding)
            .HasValue<CyclePlanPhoto>(PhotoTypeIds.CyclePlan)
            .HasValue<CultivationLogPhoto>(PhotoTypeIds.CultivationLog)
            .HasValue<HarvestLotPhoto>(PhotoTypeIds.HarvestLot)
            .HasValue<QualityClaimPhoto>(PhotoTypeIds.QualityClaim)
            .HasValue<InputItemPhoto>(PhotoTypeIds.InputItem)
            .HasValue<ProductPhoto>(PhotoTypeIds.Product)
            .HasValue<LandingPhoto>(PhotoTypeIds.Landing);

        builder.HasOne<PhotoType>().WithMany().HasForeignKey(x => x.TypeId);
        builder.Property(x => x.Name).HasMaxLength(Lengths.Name);
        builder.Property(x => x.FileKey).HasColumnName("Link").HasMaxLength(Lengths.Url);
    }
}

internal sealed class PhotoTypeConfiguration : IEntityTypeConfiguration<PhotoType>
{
    public void Configure(EntityTypeBuilder<PhotoType> builder)
    {
        builder.ToTable("PhotoTypes");

        // Ids are fixed by the code (PhotoTypeIds), not generated.
        builder.Property(x => x.Id).HasColumnName("TypeId").ValueGeneratedNever();
        builder.Property(x => x.Name).HasColumnName("TypeName").HasMaxLength(Lengths.ShortText);
        builder.HasIndex(x => x.Name).IsUnique();
        builder.HasData(PhotoTypeSeed.Types);
    }
}
