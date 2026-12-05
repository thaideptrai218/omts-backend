using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Platform;

namespace OMTS.Infrastructure.Persistence.Configurations.Platform;

/// <summary>
/// One table for the crews of the seeding sessions, the nursery batches and the harvest lots. RecordType tells the kinds apart; each kind has its own foreign key
/// and the check keeps exactly that one filled. The unique index of each kind keeps an employee on a record at most once.
/// </summary>
internal sealed class RecordEmployeeConfiguration : IEntityTypeConfiguration<RecordEmployee>
{
    public const string Seeding = "Seeding";
    public const string Nursery = "Nursery";
    public const string Harvest = "Harvest";

    public void Configure(EntityTypeBuilder<RecordEmployee> builder)
    {
        builder.ToTable("RecordEmployees", t => t.HasCheckConstraint("CK_RecordEmployees_Record",
            $"([RecordType] = N'{Seeding}' AND [SeedingRecordId] IS NOT NULL AND [NurseryBatchId] IS NULL AND [HarvestLotId] IS NULL)"
            + $" OR ([RecordType] = N'{Nursery}' AND [NurseryBatchId] IS NOT NULL AND [SeedingRecordId] IS NULL AND [HarvestLotId] IS NULL)"
            + $" OR ([RecordType] = N'{Harvest}' AND [HarvestLotId] IS NOT NULL AND [SeedingRecordId] IS NULL AND [NurseryBatchId] IS NULL)"));
        builder.HasDiscriminator<string>("RecordType")
            .HasValue<SeedingRecordEmployee>(Seeding)
            .HasValue<NurseryRecordEmployee>(Nursery)
            .HasValue<HarvestRecordEmployee>(Harvest);
        builder.Property<string>("RecordType").HasMaxLength(10);
        builder.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.EmployeeId);
    }
}

internal sealed class SeedingRecordEmployeeConfiguration : IEntityTypeConfiguration<SeedingRecordEmployee>
{
    public void Configure(EntityTypeBuilder<SeedingRecordEmployee> builder)
    {
        builder.HasOne(x => x.SeedingRecord).WithMany(r => r.Crew).HasForeignKey(x => x.SeedingRecordId);
        builder.HasIndex(x => new { x.SeedingRecordId, x.EmployeeId }).IsUnique();
    }
}

internal sealed class NurseryRecordEmployeeConfiguration : IEntityTypeConfiguration<NurseryRecordEmployee>
{
    public void Configure(EntityTypeBuilder<NurseryRecordEmployee> builder)
    {
        builder.HasOne(x => x.NurseryBatch).WithMany(b => b.Crew).HasForeignKey(x => x.NurseryBatchId);
        builder.HasIndex(x => new { x.NurseryBatchId, x.EmployeeId }).IsUnique();
    }
}

internal sealed class HarvestRecordEmployeeConfiguration : IEntityTypeConfiguration<HarvestRecordEmployee>
{
    public void Configure(EntityTypeBuilder<HarvestRecordEmployee> builder)
    {
        // One employee may be on lots of other rafts the same day (decision of 12/11/2026).
        builder.Property(x => x.LotId).HasColumnName("HarvestLotId");
        builder.HasOne(x => x.Lot).WithMany(l => l.Crew).HasForeignKey(x => x.LotId);
        builder.HasIndex(x => new { x.LotId, x.EmployeeId }).IsUnique();
    }
}
