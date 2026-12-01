using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Models;

namespace OMTS.Infrastructure.Zalo;

/// <summary>
/// The real ZNS API (<c>POST message/template</c> of business.openapi.zalo.me) with the access token of the Official Account (<see cref="IZnsAccessTokens"/>). Zalo answers HTTP 200 with <c>error</c> not 0 when it refuses a
/// message (no balance, template not approved, number not on Zalo): that is a failed delivery, never an exception. A refusal of the token itself (HTTP 401, or error -124 or -216) renews the token once and sends again; when
/// that fails too the delivery fails with <c>ZNS_AUTH</c> and the Owners are told (once). Phone numbers and tokens are never logged.
/// </summary>
internal sealed class GraphZnsSender(HttpClient http, IOptions<ZnsOptions> options, IZnsAccessTokens tokens, ILogger<GraphZnsSender> logger) : IZnsSender
{
    /// <summary>The ZNS error codes that mean the access token is wrong or ran out.</summary>
    private static readonly int[] AuthErrors = [-124, -216];

    public async Task<DeliveryResult> SendAsync(ZnsMessage message, CancellationToken cancellationToken = default)
    {
        var token = await tokens.GetAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            logger.LogWarning("A ZNS message was not sent: there is no access token ({Section}:RefreshToken or :AccessToken)", ZnsOptions.SectionName);
            return DeliveryResult.Failed("NOT_CONFIGURED");
        }

        var result = await PostAsync(message, token, cancellationToken);
        if (result.ErrorCode == "ZNS_AUTH")
        {
            var renewed = await tokens.RenewAsync(token, cancellationToken);
            if (renewed is not null && renewed != token)
            {
                result = await PostAsync(message, renewed, cancellationToken);
            }

            if (result.ErrorCode == "ZNS_AUTH")
            {
                await tokens.ReportAuthFailureAsync(cancellationToken);
            }
        }

        if (result.Succeeded)
        {
            await tokens.ReportSuccessAsync(cancellationToken);
        }

        return result;
    }

    private async Task<DeliveryResult> PostAsync(ZnsMessage message, string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "message/template")
        {
            Content = JsonContent.Create(new
            {
                phone = message.PhoneNumber,
                template_id = message.TemplateId,
                template_data = message.Data,
                tracking_id = message.TrackingId,
                mode = options.Value.TestMode ? "development" : null,
            }, options: new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }),
        };
        request.Headers.TryAddWithoutValidation("access_token", token);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                return DeliveryResult.Failed("ZNS_AUTH");
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("ZNS answered HTTP {Status}", (int)response.StatusCode);
                return DeliveryResult.Failed($"HTTP_{(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var body = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = body.RootElement;
            var error = root.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) ? number : -1;
            if (AuthErrors.Contains(error))
            {
                return DeliveryResult.Failed("ZNS_AUTH");
            }

            if (error != 0)
            {
                logger.LogWarning("ZNS refused a message (error {Error})", error);
                return DeliveryResult.Failed($"ZNS_{error}");
            }

            var id = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("msg_id", out var msg) ? msg.GetString() : null;
            return DeliveryResult.Sent(id);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning(exception, "ZNS did not answer");
            return DeliveryResult.Failed("UNAVAILABLE");
        }
    }
}
