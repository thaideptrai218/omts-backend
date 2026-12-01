using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Infrastructure.Persistence.Configurations.Sales;

internal sealed class QualityClaimConfiguration : IEntityTypeConfiguration<QualityClaim>
{
    public void Configure(EntityTypeBuilder<QualityClaim> builder)
    {
        builder.Property(x => x.Code).HasMaxLength(Lengths.Code);
        builder.HasIndex(x => x.Code).IsUnique();
        builder.HasOne(x => x.Invoice).WithMany().HasForeignKey(x => x.InvoiceId);
        builder.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        builder.HasOne(x => x.Status).WithMany().HasForeignKey(x => x.StatusId);
        builder.ReferencesAccount(nameof(QualityClaim.RespondedByAccountId));
        builder.Property(x => x.Description).HasMaxLength(QualityClaim.MaxDescriptionLength);
        builder.Property(x => x.ResponseNote).HasMaxLength(Lengths.Reason);
        builder.Property(x => x.OfferAmount).HasPrecision(18, 0);
        builder.Property(x => x.AnswerNote).HasMaxLength(Lengths.Reason);

        // BR-CLAIM-01: at most one open claim per invoice, Awaiting response or still in the exchange that follows the acceptance (BF-05.1); a finished claim does not stop a new one.
        builder.HasIndex(x => x.InvoiceId, "UX_QualityClaims_Invoice_Awaiting")
            .IsUnique()
            .HasFilter($"[StatusId] IN ({StatusIds.QualityClaim.AwaitingResponse}, {StatusIds.QualityClaim.OfferMade}, {StatusIds.QualityClaim.PriceCutRequested})");
        builder.HasIndex(x => new { x.CustomerId, x.SentAt });
        builder.HasIndex(x => new { x.StatusId, x.SentAt });
        // The after-sale report reads the claims sent in a period, whatever their status or customer.
        builder.HasIndex(x => x.SentAt);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_QualityClaim_Rejected_Has_Note", $"[StatusId] <> {StatusIds.QualityClaim.Rejected} OR [ResponseNote] IS NOT NULL");
            // An accepted claim may wait for the trader without a suggestion (Offer made) and end without one (Offer declined); what is agreed, carried out or asked for has one.
            t.HasCheckConstraint(
                "CK_QualityClaim_Offered_Has_Offer",
                $"[StatusId] NOT IN ({StatusIds.QualityClaim.Accepted}, {StatusIds.QualityClaim.Resolved}, {StatusIds.QualityClaim.PriceCutRequested}) OR [Offer] IS NOT NULL");
            t.HasCheckConstraint("CK_QualityClaim_PriceCutRequested_Has_Amount", $"[StatusId] <> {StatusIds.QualityClaim.PriceCutRequested} OR [OfferAmount] IS NOT NULL");
            t.HasCheckConstraint("CK_QualityClaim_OfferAmount", "[OfferAmount] IS NULL OR [OfferAmount] > 0");
            t.HasCheckConstraint(
                "CK_QualityClaim_Answered_By_Trader",
                $"[StatusId] NOT IN ({StatusIds.QualityClaim.Accepted}, {StatusIds.QualityClaim.OfferDeclined}, {StatusIds.QualityClaim.Resolved}, {StatusIds.QualityClaim.PriceCutRequested}) OR [AnsweredAt] IS NOT NULL");
            t.HasCheckConstraint(
                "CK_QualityClaim_Answered_Has_Response",
                $"[StatusId] = {StatusIds.QualityClaim.AwaitingResponse} OR ([RespondedAt] IS NOT NULL AND [RespondedByAccountId] IS NOT NULL)");
        });
    }
}

internal sealed class QualityClaimRoundConfiguration : IEntityTypeConfiguration<QualityClaimRound>
{
    public void Configure(EntityTypeBuilder<QualityClaimRound> builder)
    {
        builder.HasOne(x => x.Claim).WithMany(c => c.Rounds).HasForeignKey(x => x.ClaimId);
        builder.ReferencesAccount(nameof(QualityClaimRound.AccountId));
        builder.Property(x => x.Amount).HasPrecision(18, 0);
        builder.Property(x => x.Note).HasMaxLength(Lengths.Reason);

        // The moves of a claim in order, each once.
        builder.HasIndex(x => new { x.ClaimId, x.SortOrder }).IsUnique();
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_QualityClaimRound_SortOrder", "[SortOrder] >= 1");
            t.HasCheckConstraint("CK_QualityClaimRound_Amount", "[Amount] IS NULL OR [Amount] > 0");
        });
    }
}

internal sealed class QualityClaimPhotoConfiguration : IEntityTypeConfiguration<QualityClaimPhoto>
{
    public void Configure(EntityTypeBuilder<QualityClaimPhoto> builder)
    {
        builder.HasOne(x => x.Claim).WithMany(c => c.Photos).HasForeignKey(x => x.ClaimId);
        builder.Property(x => x.FileKey).HasMaxLength(Lengths.Url);

        // One file per slot and only the allowed slots.
        builder.HasIndex(x => new { x.ClaimId, x.SortOrder }).IsUnique();
        builder.ToTable(t => t.HasCheckConstraint("CK_QualityClaimPhoto_SortOrder", $"[SortOrder] BETWEEN 1 AND {QualityClaim.MaxPhotos}"));
    }
}
