using OMTS.Domain.Common;
using OMTS.Domain.Entities.CashBook;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Identity;

/// <summary>
/// The cooperative that runs OMTS (FARM-01). It has no status (SRS 27/10 §I): the record is created at deployment
/// and the Cooperative Owner keeps its profile up to date.
/// </summary>
public class Cooperative : AuditableEntity
{
    public string FullName { get; set; } = string.Empty;

    /// <summary>Used in SMS texts and on the provenance page; empty until the Owner first saves the profile.</summary>
    public string? ShortName { get; set; }

    /// <summary>Empty until the Owner first saves the profile (the deployment knows only the full name).</summary>
    public string? TaxCode { get; set; }

    public int? YearEstablished { get; set; }
    public string? OfficeAddress { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }

    /// <summary>Zalo OA or Facebook page link.</summary>
    public string? SocialLink { get; set; }

    /// <summary>Not in the SRS 27/10 profile; kept optional for older data.</summary>
    public string? LegalRepresentative { get; set; }

    /// <summary>JSON array of business line texts. Not in the SRS 27/10 profile; kept optional for older data.</summary>
    public string? BusinessLines { get; set; }

    /// <summary>
    /// Storage key of the logo shown on the public provenance page. Old logo files are never deleted, since
    /// published provenance versions may still reference them.
    /// </summary>
    public string? LogoUrl { get; set; }

    /// <summary>Storage key of the cover photo of the provenance page; a replaced or removed one is deleted.</summary>
    public string? CoverPhotoUrl { get; set; }

    /// <summary>Code of the invoice whose provenance page the introduction page shows as the example; null when none is chosen.</summary>
    public string? FeaturedInvoiceCode { get; set; }

    /// <summary>Introduction in Vietnamese, shown on the provenance page (BR-ORIGIN-02).</summary>
    public string? IntroductionVi { get; set; }

    /// <summary>Introduction in English; the page shows the Vietnamese one when it is empty (BR-ORIGIN-02).</summary>
    public string? IntroductionEn { get; set; }

    /// <summary>
    /// The receiving bank account (DEBT-01): the one active Bank account of the cash book that the VietQR codes pay into; null until one is chosen and accepted. The cash book holds the bank, the number and
    /// the holder name, so there is no second copy to keep in step.
    /// </summary>
    public Guid? ReceivingCashAccountId { get; set; }
    public CashAccount? ReceivingCashAccount { get; set; }

    /// <summary>When the Payment Notification Service last accepted the receiving account.</summary>
    public DateTimeOffset? ReceivingAcceptedAt { get; set; }

    /// <summary>The details of the chosen cash account, as the VietQR code and the bank notifications read them; null while none is chosen. Needs <see cref="ReceivingCashAccount"/> loaded.</summary>
    public ReceivingBankAccount? BankAccount => ReceivingCashAccount is { Kind: CashAccountKind.Bank, BankBin: { } bin } account
        ? new ReceivingBankAccount
        {
            BankBin = bin,
            BankName = account.ProviderName,
            AccountNumber = account.AccountNumber,
            AccountHolderName = account.HolderName,
            AcceptedAt = ReceivingAcceptedAt ?? default,
        }
        : null;

    /// <summary>HARVEST-03: greater than 0, 50 when OMTS is first set up. Used only for lots recorded after a change (BR-HARVEST-06).</summary>
    public decimal AverageKgPerCage { get; set; } = 50m;

    /// <summary>HARVEST-03: a whole number of at least 1, 3 when OMTS is first set up. Applies to every lot still for sale from the next daily close check (BR-HARVEST-06).</summary>
    public int DaysBeforeAutoClose { get; set; } = 3;

    /// <summary>How the cost of input items is kept; Fixed when OMTS is first set up.</summary>
    public InputCostMethod InputCostMethod { get; set; } = InputCostMethod.Fixed;

    /// <summary>Whether a document may take an input item or seed lot below zero; true when OMTS is first set up.</summary>
    public bool AllowNegativeInputQuantity { get; set; } = true;

    /// <summary>Customers over the debt limit are flagged on the customer list and the invoice form; off when OMTS is first set up.</summary>
    public bool CustomerDebtWarningEnabled { get; set; }

    /// <summary>The most a customer may owe (VND, whole); null: the amount is not a limit. Only read while the warning is on.</summary>
    public decimal? CustomerMaxDebtAmount { get; set; }

    /// <summary>The most days a customer may owe, counted from the oldest unpaid debt invoice; null: the days are not a limit. Only read while the warning is on.</summary>
    public int? CustomerMaxDebtDays { get; set; }

    /// <summary>True: over the limit is only a warning. False: an invoice that leaves a debt for a customer over the limit is refused.</summary>
    public bool CustomerAllowMoreDebtOverLimit { get; set; } = true;

    /// <summary>A walk-in invoice must be paid in full; true when OMTS is first set up.</summary>
    public bool CustomerNoDebtForWalkIn { get; set; } = true;

    /// <summary>BR-CLAIM-01: the days after the invoice date in which the trader can still report a quality problem, and so ask for a return; 3 when OMTS is first set up. Used for invoices saved after a change; each invoice keeps its own last day. The Cooperative can record a return at any time.</summary>
    public int ClaimWindowDays { get; set; } = DefaultClaimWindowDays;

    public const int DefaultClaimWindowDays = 3;
    public const int MaxClaimWindowDays = 365;

    /// <summary>Optional fields of a customer profile the cooperative makes required (the name and the first phone number always are).</summary>
    public bool CustomerRequirePhoneNumber2 { get; set; }
    public bool CustomerRequireEmail { get; set; }
    public bool CustomerRequireGender { get; set; }
    public bool CustomerRequireBirthDate { get; set; }
    public bool CustomerRequireAddress { get; set; }
    public bool CustomerRequireFacebook { get; set; }
    public bool CustomerRequireBank { get; set; }
    public bool CustomerRequireTaxCode { get; set; }

    /// <summary>How far from the point of an attendance session (metres) a scan still counts; 150 when OMTS is first set up. The accuracy of the position, at most 100 m, is added on top.</summary>
    public int AttendanceRadiusMeters { get; set; } = 150;

    /// <summary>The metres a scan is allowed beyond the radius when the position of the session carries no accuracy (a Zalo position has none); 50 when OMTS is first set up, at most 100. A browser session adds its own accuracy instead, at most 100.</summary>
    public int AttendanceGpsAllowanceMeters { get; set; } = 50;

    /// <summary>How long a new attendance session lasts and by how much an extension lengthens it (minutes); 15 when OMTS is first set up.</summary>
    public int AttendanceSessionMinutes { get; set; } = 15;

    /// <summary>Whether a scan needs the position of the employee and a session the position of the person who opens it; true when OMTS is first set up.</summary>
    public bool AttendanceRequireLocation { get; set; } = true;

    public ICollection<FarmingZone> FarmingZones { get; set; } = [];
    public ICollection<Employee> Employees { get; set; } = [];
    public ICollection<Customer> Customers { get; set; } = [];
    public ICollection<CooperativeCertification> Certifications { get; set; } = [];
}


