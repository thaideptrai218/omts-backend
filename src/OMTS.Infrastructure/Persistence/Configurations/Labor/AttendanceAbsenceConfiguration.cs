using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

internal sealed class AttendanceAbsenceConfiguration : IEntityTypeConfiguration<AttendanceAbsence>
{
    public void Configure(EntityTypeBuilder<AttendanceAbsence> builder)
    {
        builder.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId);
        builder.HasOne(x => x.WorkDayPlan).WithMany().HasForeignKey(x => x.WorkDayPlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Substitute).WithMany().HasForeignKey(x => x.SubstituteEmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Reason).HasMaxLength(Lengths.Reason);

        // One mark per employee, day and plan; the mark of the whole day (no plan) is outside the first index, so it has its own.
        builder.HasIndex(x => new { x.EmployeeId, x.Date, x.WorkDayPlanId }).IsUnique().HasFilter("[WorkDayPlanId] IS NOT NULL");
        builder.HasIndex(x => new { x.EmployeeId, x.Date }).IsUnique().HasDatabaseName("UX_AttendanceAbsences_Employee_Date_WholeDay").HasFilter("[WorkDayPlanId] IS NULL");
        builder.HasIndex(x => x.Date);
        builder.HasIndex(x => x.WorkDayPlanId);
        builder.HasIndex(x => x.SubstituteEmployeeId);
    }
}
