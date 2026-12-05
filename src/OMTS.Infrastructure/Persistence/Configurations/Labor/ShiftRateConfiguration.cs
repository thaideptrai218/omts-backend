using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

/// <summary>The shift rates, in <c>JobTypeRates</c> next to the hourly rates (<see cref="JobTypeRateConfiguration"/>).</summary>
internal sealed class ShiftRateConfiguration : IEntityTypeConfiguration<ShiftRate>
{
    public void Configure(EntityTypeBuilder<ShiftRate> builder)
    {
        builder.Property(x => x.Amount).HasColumnName("Amount").HasPrecision(18, 0);
        builder.HasOne(x => x.JobType).WithMany(j => j.ShiftRates).HasForeignKey(x => x.JobTypeId);
    }
}
