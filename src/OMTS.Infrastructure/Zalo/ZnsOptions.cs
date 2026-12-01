namespace OMTS.Infrastructure.Zalo;

/// <summary>
/// "Zalo:Zns" section, the sending side of the ZNS messages (the templates and the Mini App link are <c>WorkInvitationZnsOptions</c> in the same section). The access of the Official Account is renewed by the server:
/// <c>RefreshToken</c> (secret; from the Zalo app of the Official Account) starts it, <c>AppId</c> and <c>SecretKey</c> (default <c>Zalo:AppSecret</c>) are the app that asks for the new tokens, and every new pair is kept in the
/// database (<c>ZnsCredentials</c>), where it replaces these values. <c>AccessToken</c> alone (no refresh token) is a fixed token that is never renewed: it lasts about 25 hours, so it only suits a trial.
/// With no token a message is not sent (logged). <c>TestMode</c> sends in the development mode of ZNS, which reaches only the numbers registered as testers.
/// </summary>
public sealed class ZnsOptions
{
    public const string SectionName = "Zalo:Zns";

    public string AccessToken { get; set; } = "";

    public string RefreshToken { get; set; } = "";

    public string AppId { get; set; } = "";

    /// <summary>Secret key of the Zalo app that owns the Official Account; empty = <c>Zalo:AppSecret</c>.</summary>
    public string SecretKey { get; set; } = "";

    public string BaseUrl { get; set; } = "https://business.openapi.zalo.me/";

    public string OAuthBaseUrl { get; set; } = "https://oauth.zaloapp.com/";

    public bool TestMode { get; set; }
}
