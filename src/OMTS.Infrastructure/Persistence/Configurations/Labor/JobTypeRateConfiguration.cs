using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

/// <summary>
/// One table for the hourly and the shift rates of the job types: <c>Kind</c> tells them apart and both keep their amount in <c>Amount</c>. A job type has at
/// most one rate of a kind per date, and every amount is above zero.
/// </summary>
internal sealed class JobTypeRateConfiguration : IEntityTypeConfiguration<JobTypeRate>
{
    public const string HourKind = "Hour";
    public const string ShiftKind = "Shift";

    public void Configure(EntityTypeBuilder<JobTypeRate> builder)
    {
        builder.ToTable("JobTypeRates", t =>
        {
            // The amount column is nullable, as EF maps the column of a derived type: the check also refuses a missing amount.
            t.HasCheckConstraint("CK_JobTypeRates_Amount", "[Amount] IS NOT NULL AND [Amount] > 0");
            t.HasCheckConstraint("CK_JobTypeRates_Kind", $"[Kind] IN (N'{HourKind}', N'{ShiftKind}')");
        });
        builder.HasDiscriminator<string>("Kind").HasValue<PayRate>(HourKind).HasValue<ShiftRate>(ShiftKind);
        builder.Property<string>("Kind").HasMaxLength(10);
        builder.HasIndex("JobTypeId", "Kind", "EffectiveFrom").IsUnique();
        builder.ReferencesAccount(nameof(JobTypeRate.EnteredByAccountId));
    }
}
