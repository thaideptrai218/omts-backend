using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Infrastructure.Persistence.Configurations.Harvest;

internal sealed class HarvestLotCageDisputeConfiguration : IEntityTypeConfiguration<HarvestLotCageDispute>
{
    public void Configure(EntityTypeBuilder<HarvestLotCageDispute> builder)
    {
        builder.HasOne(x => x.Lot).WithMany(l => l.CageDisputes).HasForeignKey(x => x.LotId).OnDelete(DeleteBehavior.Restrict);
        builder.ReferencesAccount(nameof(HarvestLotCageDispute.ReportedByAccountId), nameof(HarvestLotCageDispute.AnsweredByAccountId));
        builder.Property(x => x.CooperativeKg).HasPrecision(18, 3);
        builder.Property(x => x.TraderKg).HasPrecision(18, 3);
        builder.Property(x => x.AnswerKg).HasPrecision(18, 3);
        builder.Property(x => x.TraderNote).HasMaxLength(LotWeighingRounds.MaxNoteLength);
        builder.Property(x => x.AnswerNote).HasMaxLength(LotWeighingRounds.MaxNoteLength);

        // A cage is reported once in a report.
        builder.HasIndex(x => new { x.LotId, x.Round, x.CageNumber }).IsUnique();
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_HarvestLotCageDispute_Round", "[Round] >= 1");
            t.HasCheckConstraint("CK_HarvestLotCageDispute_CageNumber", "[CageNumber] >= 1");
            t.HasCheckConstraint("CK_HarvestLotCageDispute_TraderKg", "[TraderKg] > 0");
        });
    }
}
