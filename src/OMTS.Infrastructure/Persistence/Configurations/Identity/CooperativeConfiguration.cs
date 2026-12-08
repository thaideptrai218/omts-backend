using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OMTS.Domain.Entities.Identity;

namespace OMTS.Infrastructure.Persistence.Configurations.Identity;

internal sealed class CooperativeConfiguration : IEntityTypeConfiguration<Cooperative>
{
    // FARM-01 introduction, per language (no SRS limit; about two pages of text).
    private const int Introduction = 4000;

    public void Configure(EntityTypeBuilder<Cooperative> builder)
    {
        // FARM-01 allows 255 characters for names.
        builder.Property(x => x.FullName).HasMaxLength(255);
        builder.Property(x => x.ShortName).HasMaxLength(Lengths.ShortText);
        builder.Property(x => x.TaxCode).HasMaxLength(Lengths.Phone);
        builder.HasIndex(x => x.TaxCode).IsUnique();
        builder.Property(x => x.OfficeAddress).HasMaxLength(Lengths.Address);
        builder.Property(x => x.PhoneNumber).HasMaxLength(Lengths.Phone);
        builder.Property(x => x.Email).HasMaxLength(Lengths.Email);
        builder.Property(x => x.Website).HasMaxLength(Lengths.Url);
        builder.Property(x => x.SocialLink).HasMaxLength(Lengths.Url);
        builder.Property(x => x.LegalRepresentative).HasMaxLength(255);
        builder.Property(x => x.BusinessLines).HasMaxLength(Lengths.LongText);
        builder.Property(x => x.LogoUrl).HasMaxLength(Lengths.Url);
        builder.Property(x => x.FeaturedInvoiceCode).HasMaxLength(Lengths.ShortText);
        builder.Property(x => x.CoverPhotoUrl).HasMaxLength(Lengths.Url);
        builder.Property(x => x.IntroductionVi).HasMaxLength(Introduction);
        builder.Property(x => x.IntroductionEn).HasMaxLength(Introduction);
        builder.Property(x => x.AverageKgPerCage).HasPrecision(9, 2);
        builder.Property(x => x.CustomerMaxDebtAmount).HasPrecision(18, 0);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_Cooperative_CustomerMaxDebtAmount", "[CustomerMaxDebtAmount] IS NULL OR [CustomerMaxDebtAmount] > 0");
            t.HasCheckConstraint("CK_Cooperative_CustomerMaxDebtDays", "[CustomerMaxDebtDays] IS NULL OR [CustomerMaxDebtDays] >= 1");
            t.HasCheckConstraint("CK_Cooperative_ClaimWindowDays", "[ClaimWindowDays] BETWEEN 1 AND 365");
            t.HasCheckConstraint("CK_Cooperative_AverageKgPerCage", "[AverageKgPerCage] > 0");
            t.HasCheckConstraint("CK_Cooperative_DaysBeforeAutoClose", "[DaysBeforeAutoClose] >= 1");
            t.HasCheckConstraint("CK_Cooperative_AttendanceRadiusMeters", "[AttendanceRadiusMeters] BETWEEN 10 AND 5000");
            t.HasCheckConstraint("CK_Cooperative_AttendanceGpsAllowanceMeters", "[AttendanceGpsAllowanceMeters] BETWEEN 0 AND 100");
            t.HasCheckConstraint("CK_Cooperative_AttendanceSessionMinutes", "[AttendanceSessionMinutes] BETWEEN 1 AND 239");
        });

        // The account the VietQR codes pay into is a Bank account of the cash book; the cash book cannot lose it while it is chosen.
        builder.HasOne(x => x.ReceivingCashAccount).WithMany().HasForeignKey(x => x.ReceivingCashAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.Ignore(x => x.BankAccount);
    }
}
