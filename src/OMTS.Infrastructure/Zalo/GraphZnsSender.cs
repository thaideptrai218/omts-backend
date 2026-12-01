using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Models;

namespace OMTS.Infrastructure.Zalo;

/// <summary>
/// The real ZNS API (<c>POST message/template</c> of business.openapi.zalo.me) with the access token of the Official Account. Zalo answers HTTP 200 with <c>error</c> ≠ 0 when it refuses a message (no balance,
/// template not approved, number not on Zalo): that is a failed delivery, never an exception. Phone numbers and tokens are never logged.
/// </summary>
internal sealed class GraphZnsSender(HttpClient http, IOptions<ZnsOptions> options, ILogger<GraphZnsSender> logger) : IZnsSender
{
    public async Task<DeliveryResult> SendAsync(ZnsMessage message, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.AccessToken))
        {
            logger.LogWarning("A ZNS message was not sent: {Section}:AccessToken is not set", ZnsOptions.SectionName);
            return DeliveryResult.Failed("NOT_CONFIGURED");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "message/template")
        {
            Content = JsonContent.Create(new
            {
                phone = message.PhoneNumber,
                template_id = message.TemplateId,
                template_data = message.Data,
                tracking_id = message.TrackingId,
                mode = settings.TestMode ? "development" : null,
            }, options: new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }),
        };
        request.Headers.TryAddWithoutValidation("access_token", settings.AccessToken);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("ZNS answered HTTP {Status}", (int)response.StatusCode);
                return DeliveryResult.Failed($"HTTP_{(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var body = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = body.RootElement;
            var error = root.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) ? number : -1;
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
