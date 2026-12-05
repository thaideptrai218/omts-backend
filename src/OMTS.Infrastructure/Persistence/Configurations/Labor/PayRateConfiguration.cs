using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

/// <summary>The hourly rates, in <c>JobTypeRates</c> next to the shift rates (<see cref="JobTypeRateConfiguration"/>).</summary>
internal sealed class PayRateConfiguration : IEntityTypeConfiguration<PayRate>
{
    public void Configure(EntityTypeBuilder<PayRate> builder)
    {
        builder.Property(x => x.HourlyRate).HasColumnName("Amount").HasPrecision(18, 0);
        builder.HasOne(x => x.JobType).WithMany(j => j.Rates).HasForeignKey(x => x.JobTypeId);
    }
}
