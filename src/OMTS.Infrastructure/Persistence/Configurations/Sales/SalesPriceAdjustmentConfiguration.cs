using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Infrastructure.Persistence.Configurations.Sales;

internal sealed class SalesPriceAdjustmentConfiguration : IEntityTypeConfiguration<SalesPriceAdjustment>
{
    public void Configure(EntityTypeBuilder<SalesPriceAdjustment> builder)
    {
        builder.Ignore(x => x.IsStanding);
        builder.Property(x => x.Code).HasMaxLength(Lengths.Code);
        builder.HasIndex(x => x.Code).IsUnique();
        builder.HasOne(x => x.Claim).WithMany().HasForeignKey(x => x.ClaimId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(x => x.Invoice).WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.NoAction);
        builder.ReferencesAccount(nameof(SalesPriceAdjustment.RecordedByAccountId));
        builder.ReferencesAccount(nameof(SalesPriceAdjustment.CancelledByAccountId));
        builder.Property(x => x.Reason).HasMaxLength(Lengths.Reason);
        builder.Property(x => x.CancelReason).HasMaxLength(Lengths.Reason);
        builder.Property(x => x.Amount).HasPrecision(18, 0);
        builder.Property(x => x.DebtPart).HasPrecision(18, 0);
        builder.Property(x => x.RefundPart).HasPrecision(18, 0);

        // A claim is carried out once: at most one adjustment of it that is not cancelled.
        builder.HasIndex(x => x.ClaimId, "UX_SalesPriceAdjustments_Claim_Standing").IsUnique().HasFilter("[CancelledAt] IS NULL");
        builder.HasIndex(x => x.InvoiceId);
        builder.HasIndex(x => x.CustomerId);
        builder.HasIndex(x => x.AdjustmentDate);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SalesPriceAdjustment_Amount", "[Amount] > 0");
            t.HasCheckConstraint("CK_SalesPriceAdjustment_Parts_Make_Amount", "[DebtPart] >= 0 AND [RefundPart] >= 0 AND [DebtPart] + [RefundPart] = [Amount]");
            t.HasCheckConstraint(
                "CK_SalesPriceAdjustment_Cancelled_Has_Reason",
                "[CancelledAt] IS NULL OR ([CancelReason] IS NOT NULL AND [CancelledByAccountId] IS NOT NULL)");
        });
    }
}
