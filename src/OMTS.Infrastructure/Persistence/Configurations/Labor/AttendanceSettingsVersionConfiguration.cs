using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

internal sealed class AttendanceSettingsVersionConfiguration : IEntityTypeConfiguration<AttendanceSettingsVersion>
{
    public void Configure(EntityTypeBuilder<AttendanceSettingsVersion> builder)
    {
        builder.HasIndex(x => x.EffectiveFrom).IsUnique();
        builder.HasMany(x => x.Tiers).WithOne(t => t.Version).HasForeignKey(t => t.VersionId);
        builder.ReferencesAccount(nameof(AttendanceSettingsVersion.EnteredByAccountId));
        builder.ToTable(t =>
        {
            t.HasCheckConstraint(
                "CK_AttendanceSettingsVersions_Break",
                "([BreakStart] IS NULL AND [BreakEnd] IS NULL) OR ([BreakStart] IS NOT NULL AND [BreakEnd] IS NOT NULL AND [BreakEnd] > [BreakStart])");
        });
    }
}

internal sealed class AttendanceTierConfiguration : IEntityTypeConfiguration<AttendanceTier>
{
    public void Configure(EntityTypeBuilder<AttendanceTier> builder)
    {
        builder.Property(x => x.Shifts).HasPrecision(5, 1);
        builder.HasIndex(x => new { x.VersionId, x.FromMinutes });
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_AttendanceTiers_Minutes", "[FromMinutes] >= 0 AND ([ToMinutes] IS NULL OR [ToMinutes] > [FromMinutes])");
            t.HasCheckConstraint("CK_AttendanceTiers_Shifts", "[Shifts] > 0");
        });
    }
}

internal sealed class WorkShiftConfiguration : IEntityTypeConfiguration<WorkShift>
{
    public void Configure(EntityTypeBuilder<WorkShift> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(WorkShift.MaxName);
        builder.HasIndex(x => x.Name).IsUnique();
        builder.HasMany(x => x.Zones).WithOne(z => z.WorkShift).HasForeignKey(z => z.WorkShiftId);
        builder.ToTable(t => t.HasCheckConstraint("CK_WorkShifts_Break", "[BreakMinutes] >= 0 AND [BreakMinutes] <= 480"));
    }
}

internal sealed class WorkShiftZoneConfiguration : IEntityTypeConfiguration<WorkShiftZone>
{
    public void Configure(EntityTypeBuilder<WorkShiftZone> builder)
    {
        builder.HasOne(x => x.Zone).WithMany().HasForeignKey(x => x.ZoneId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.WorkShiftId, x.ZoneId }).IsUnique();
    }
}
