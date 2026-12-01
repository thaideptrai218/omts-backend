using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace OMTS.Infrastructure.Zalo;

/// <summary>What the Zalo OAuth server answered to a refresh: new tokens, a refusal of the refresh token (<paramref name="Rejected"/>: it is wrong, used or expired, only a person can fix it), or no answer.</summary>
internal sealed record ZnsTokenRefresh(bool Succeeded, string? AccessToken, string? RefreshToken, int ExpiresInSeconds, bool Rejected, string? Error)
{
    public static ZnsTokenRefresh Unavailable(string error) => new(false, null, null, 0, false, error);
}

/// <summary>Exchanges the refresh token of the Official Account for a new access token and a new refresh token.</summary>
internal interface IZnsTokenRefresher
{
    Task<ZnsTokenRefresh> RefreshAsync(string appId, string secretKey, string refreshToken, CancellationToken cancellationToken);
}

/// <summary>
/// <c>POST https://oauth.zaloapp.com/v4/oa/access_token</c> with the header <c>secret_key</c> and the form <c>refresh_token</c>, <c>app_id</c>, <c>grant_type=refresh_token</c>, as the Zalo Official Account API describes
/// it; the answer holds <c>access_token</c>, <c>refresh_token</c> and <c>expires_in</c> (seconds, as text). The shape is written from the documentation and has not been run against Zalo: verify it before relying on it.
/// Neither token is logged.
/// </summary>
internal sealed class ZaloOaTokenClient(HttpClient http, ILogger<ZaloOaTokenClient> logger) : IZnsTokenRefresher
{
    public async Task<ZnsTokenRefresh> RefreshAsync(string appId, string secretKey, string refreshToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "v4/oa/access_token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["refresh_token"] = refreshToken, ["app_id"] = appId, ["grant_type"] = "refresh_token" }),
        };
        request.Headers.TryAddWithoutValidation("secret_key", secretKey);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var body = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = body.RootElement;
            if (root.TryGetProperty("access_token", out var access) && access.GetString() is { Length: > 0 } token
                && root.TryGetProperty("refresh_token", out var refresh) && refresh.GetString() is { Length: > 0 } next)
            {
                var seconds = root.TryGetProperty("expires_in", out var expires)
                    && int.TryParse(expires.ValueKind == JsonValueKind.String ? expires.GetString() : expires.GetRawText(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed : 90_000;
                return new ZnsTokenRefresh(true, token, next, seconds, false, null);
            }

            var error = root.TryGetProperty("error", out var code) ? code.ToString() : ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
            logger.LogWarning("Zalo refused the refresh of the Official Account token (error {Error})", error);
            return new ZnsTokenRefresh(false, null, null, 0, Rejected: (int)response.StatusCode < 500, error);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning(exception, "Zalo did not answer the refresh of the Official Account token");
            return ZnsTokenRefresh.Unavailable("UNAVAILABLE");
        }
    }
}
