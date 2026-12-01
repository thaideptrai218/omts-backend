using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

internal sealed class AttendanceSessionConfiguration : IEntityTypeConfiguration<AttendanceSession>
{
    public void Configure(EntityTypeBuilder<AttendanceSession> builder)
    {
        builder.HasOne(x => x.WorkDayPlan).WithMany().HasForeignKey(x => x.WorkDayPlanId).OnDelete(DeleteBehavior.Restrict);
        builder.ReferencesAccount(nameof(AttendanceSession.OpenedByAccountId));
        builder.Property(x => x.OriginLatitude).HasPrecision(9, 6);
        builder.Property(x => x.OriginLongitude).HasPrecision(9, 6);

        // One open session per plan and action; a session that ended without being closed is closed by the service before the next one opens.
        builder.HasIndex(x => new { x.WorkDayPlanId, x.IsCheckIn }).IsUnique().HasDatabaseName("UX_AttendanceSessions_Plan_Action_Open").HasFilter("[ClosedAt] IS NULL");
        builder.HasIndex(x => x.OpenedByAccountId);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_AttendanceSessions_Origin", "([OriginLatitude] IS NULL AND [OriginLongitude] IS NULL) OR ([OriginLatitude] BETWEEN -90 AND 90 AND [OriginLongitude] BETWEEN -180 AND 180)");
            t.HasCheckConstraint("CK_AttendanceSessions_Radius", "[RadiusMeters] >= 1");
            t.HasCheckConstraint("CK_AttendanceSessions_GpsAllowance", "[GpsAllowanceMeters] >= 0");
            t.HasCheckConstraint("CK_AttendanceSessions_Period", "[ExpiresAt] > [OpenedAt]");
        });
    }
}

internal sealed class AttendanceScanAttemptConfiguration : IEntityTypeConfiguration<AttendanceScanAttempt>
{
    public void Configure(EntityTypeBuilder<AttendanceScanAttempt> builder)
    {
        builder.HasOne(x => x.Session).WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.WorkDayPlan).WithMany().HasForeignKey(x => x.WorkDayPlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Latitude).HasPrecision(9, 6);
        builder.Property(x => x.Longitude).HasPrecision(9, 6);
        builder.Property(x => x.DeviceHash).HasMaxLength(64).IsUnicode(false);
        builder.Property(x => x.ReasonCode).HasMaxLength(Lengths.Code);
        builder.Property(x => x.ZaloUserId).HasMaxLength(Lengths.ShortText);

        // A device records one person in a session: a second person on the same device is refused, also when two scans arrive at once.
        builder.HasIndex(x => new { x.SessionId, x.DeviceHash }).IsUnique().HasDatabaseName("UX_AttendanceScanAttempts_Session_Device_Accepted")
            .HasFilter("[Outcome] = 'Accepted' AND [DeviceHash] IS NOT NULL");
        builder.HasIndex(x => new { x.EmployeeId, x.Date });
        builder.HasIndex(x => new { x.WorkDayPlanId, x.EmployeeId });
        builder.HasIndex(x => x.SessionId);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_AttendanceScanAttempts_Outcome", "[Outcome] IN ('Accepted', 'Refused')");
            t.HasCheckConstraint("CK_AttendanceScanAttempts_Reason", "([Outcome] = 'Accepted' AND [ReasonCode] IS NULL) OR ([Outcome] = 'Refused' AND [ReasonCode] IS NOT NULL)");
        });
    }
}
