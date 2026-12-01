namespace OMTS.Infrastructure.Zalo;

/// <summary>
/// "Zalo:Zns" section, the sending side of the ZNS messages (the templates and the Mini App link are <c>WorkInvitationZnsOptions</c> in the same section). <c>AccessToken</c> is the access token of the
/// Official Account that sends ZNS (it holds the balance); user-secrets or environment only. With <c>Provider</c> Graph and no token a message is not sent (logged), so a deployment without the OA sends none.
/// <c>TestMode</c> sends in the development mode of ZNS, which reaches only the numbers registered as testers.
/// </summary>
public sealed class ZnsOptions
{
    public const string SectionName = "Zalo:Zns";

    public string AccessToken { get; set; } = "";

    public string BaseUrl { get; set; } = "https://business.openapi.zalo.me/";

    public bool TestMode { get; set; }
}
