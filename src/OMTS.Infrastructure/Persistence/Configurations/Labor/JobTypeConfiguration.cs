using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Infrastructure.Persistence.Configurations.Labor;

internal sealed class JobTypeConfiguration : IEntityTypeConfiguration<JobType>
{
    public void Configure(EntityTypeBuilder<JobType> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(Lengths.ShortText);
        builder.HasIndex(x => x.Name).IsUnique();
        // One job type In Use per kind of work-day plan; a discontinued one may keep the kind, and resuming it is refused while another holds it.
        builder.HasIndex(x => x.PlanKind).IsUnique().HasFilter("[PlanKind] IS NOT NULL AND [StatusId] = 101");
        builder.ToTable(t => t.HasCheckConstraint("CK_JobTypes_PlanKind", "[PlanKind] IS NULL OR [PlanKind] IN ('Harvest', 'Nursery', 'Seeding')"));
    }
}
