using Microsoft.Extensions.Logging;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Models;

namespace OMTS.Infrastructure.Zalo;

/// <summary>ZNS stand-in for Development and tests (<c>Zalo:Provider</c> Fake): the message is only logged, without the phone number.</summary>
public sealed class FakeZnsSender(ILogger<FakeZnsSender> logger) : IZnsSender
{
    public Task<DeliveryResult> SendAsync(ZnsMessage message, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Fake ZNS template {Template} for {Tracking}", message.TemplateId, message.TrackingId);
        return Task.FromResult(DeliveryResult.Sent(message.TrackingId));
    }
}
