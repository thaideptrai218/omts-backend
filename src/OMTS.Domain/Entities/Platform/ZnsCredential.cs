namespace OMTS.Domain.Entities.Platform;

/// <summary>
/// The access of the cooperative's Zalo Official Account to ZNS (the message that rings an invited employee): the current access token with its expiry and the refresh token that makes the next one (both protected with Data Protection). One row
/// (<see cref="Key"/> "oa"). Zalo gives a new refresh token with each refresh and the old one stops working, so the row is the only copy that matters; the values in the configuration only start it.
/// <see cref="AuthFailureNotifiedAt"/> is when the Owners were told that Zalo refused the credentials; it is cleared by the next success, so a long failure is told once.
/// </summary>
public class ZnsCredential
{
    public const string OfficialAccountKey = "oa";

    public string Key { get; set; } = OfficialAccountKey;
    public string? AccessToken { get; set; }
    public DateTimeOffset? AccessTokenExpiresAt { get; set; }
    public string? RefreshToken { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? AuthFailureNotifiedAt { get; set; }

    /// <summary>The SHA-256 (hex) of the last refresh token Zalo rejected, so that token is not tried again; a different one in the configuration is.</summary>
    public string? RejectedRefreshTokenHash { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
