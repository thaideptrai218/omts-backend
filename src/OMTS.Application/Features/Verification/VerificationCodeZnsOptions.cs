namespace OMTS.Application.Features.Verification;

/// <summary>
/// "Zalo:Zns" section: the ZNS template that carries a verification code (owner decision of 06/12/2026: codes go through Zalo, not SMS).
/// <c>VerificationCodeTemplateId</c> is the id of the approved OTP template of the Official Account; while it is empty, codes go by SMS as before.
/// <c>VerificationCodeParameter</c> is the name of the template parameter that holds the 6 digits (<c>otp</c> unless the template names it otherwise).
/// </summary>
public sealed class VerificationCodeZnsOptions
{
    public const string SectionName = "Zalo:Zns";

    public string VerificationCodeTemplateId { get; set; } = "";

    public string VerificationCodeParameter { get; set; } = "otp";
}
