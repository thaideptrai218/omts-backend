using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Infrastructure.Persistence.Configurations.Sales;

internal sealed class PurchaseRequestConfiguration : IEntityTypeConfiguration<PurchaseRequest>
{
    public void Configure(EntityTypeBuilder<PurchaseRequest> b)
    {
        b.Property(x => x.CancelReason).HasMaxLength(Lengths.Reason);
        b.HasIndex(x => new { x.CustomerId, x.SentAt });
        b.HasIndex(x => new { x.StatusId, x.SentAt });
        b.Property(x => x.Code).HasMaxLength(Lengths.Code);
        b.Property(x => x.ProductName).HasMaxLength(Lengths.Name);
        b.Property(x => x.Note).HasMaxLength(Lengths.Reason);
        b.Property(x => x.ResponseNote).HasMaxLength(Lengths.Reason);
        b.Property(x => x.StaffingNote).HasMaxLength(500);
        b.Property(x => x.PricePerKg).HasPrecision(18, 0);
        b.Property(x => x.ProposedPricePerKg).HasPrecision(18, 0);
        b.Property(x => x.ProposalNote).HasMaxLength(Lengths.Reason);
        b.Property(x => x.CounterNote).HasMaxLength(Lengths.Reason);
        b.ReferencesAccount(nameof(PurchaseRequest.ProposedByAccountId));
        b.ReferencesAccount(nameof(PurchaseRequest.PlacedByAccountId));
        b.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasOne(x => x.Status).WithMany().HasForeignKey(x => x.StatusId);
        b.ReferencesAccount(nameof(PurchaseRequest.RespondedByAccountId));
        b.ReferencesAccount(nameof(PurchaseRequest.HarvestCompletedByAccountId));
        b.HasIndex(x => x.Code).IsUnique().HasFilter("[Code] <> N''");
        b.HasIndex(x => new { x.CustomerId, x.ClientOperationId }).IsUnique().HasFilter("[ClientOperationId] <> '00000000-0000-0000-0000-000000000000'");
        b.HasIndex(x => new { x.StatusId, x.CreatedAt });
        b.HasIndex(x => new { x.CustomerId, x.CreatedAt });
        b.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PurchaseRequest_Accepted_Has_Response",
                $"[StatusId] <> {StatusIds.PurchaseRequest.Accepted} OR ([AcceptedCages] IS NOT NULL AND [AgreedPickupDate] IS NOT NULL AND [PayLaterAgreed] IS NOT NULL)");
            t.HasCheckConstraint("CK_PurchaseRequest_Declined_Has_Note", $"[StatusId] <> {StatusIds.PurchaseRequest.Declined} OR [ResponseNote] IS NOT NULL");
        });
        // Who marked the harvest done is kept with the time, and both are cleared together (decision of 11/11/2026).
        b.ToTable(t => t.HasCheckConstraint("CK_PurchaseRequest_HarvestCompleted",
            "([HarvestCompletedAt] IS NULL AND [HarvestCompletedByAccountId] IS NULL) OR ([HarvestCompletedAt] IS NOT NULL AND [HarvestCompletedByAccountId] IS NOT NULL)"));
        b.ToTable(t => t.HasCheckConstraint("CK_PurchaseRequest_Cages",
            "[RequestedCages] > 0 AND ([AcceptedCages] IS NULL OR ([AcceptedCages] > 0 AND [AcceptedCages] <= [RequestedCages]))"));
        // Owner decision of 29/11/2026: whole VND above 0; a proposal has fewer or as many cages as asked and is answered at most once.
        b.ToTable(t => t.HasCheckConstraint("CK_PurchaseRequest_Prices",
            "([PricePerKg] IS NULL OR [PricePerKg] > 0) AND ([ProposedPricePerKg] IS NULL OR [ProposedPricePerKg] > 0)"));
        b.ToTable(t => t.HasCheckConstraint("CK_PurchaseRequest_Proposal",
            "([ProposedAt] IS NULL AND [ProposedCages] IS NULL AND [ProposedPricePerKg] IS NULL AND [ProposedPickupDate] IS NULL AND [ProposedByAccountId] IS NULL AND [ProposalAgreedAt] IS NULL) OR " +
            "([ProposedAt] IS NOT NULL AND [ProposedCages] IS NOT NULL AND [ProposedCages] > 0 AND [ProposedCages] <= [RequestedCages] AND " +
            "[ProposedPricePerKg] IS NOT NULL AND [ProposedPickupDate] IS NOT NULL AND [ProposedByAccountId] IS NOT NULL)"));
        b.ToTable(t => t.HasCheckConstraint("CK_PurchaseRequest_Staffing",
            "([PlannedCages] IS NULL AND [WorkDate] IS NULL AND [PlannedPickupDate] IS NULL AND [CagesPerEmployeePerDay] IS NULL) OR " +
            "([PlannedCages] IS NOT NULL AND [PlannedCages] > 0 AND [PlannedCages] <= [RequestedCages] AND " +
            "[WorkDate] IS NOT NULL AND [PlannedPickupDate] IS NOT NULL AND [WorkDate] <= [PlannedPickupDate] AND " +
            "[CagesPerEmployeePerDay] IS NOT NULL AND [CagesPerEmployeePerDay] > 0)"));
    }
}
