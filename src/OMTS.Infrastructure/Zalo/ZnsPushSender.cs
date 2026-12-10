using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Models;
using OMTS.Application.Features.Notifications;

namespace OMTS.Infrastructure.Zalo;

/// <summary>
/// <c>Push:Provider = Zns</c>: a notification rings the recipient's phone through the Official Account (<see cref="NotificationZns"/>). It only puts the message on the ZNS queue, so a
/// save never waits for Zalo; what Zalo answers is logged by <see cref="ZnsDeliveryHostedService"/>.
/// </summary>
internal sealed class ZnsPushSender(IServiceScopeFactory scopes, IZnsOutbox outbox, ILogger<ZnsPushSender> logger) : IPushSender
{
    public async Task<DeliveryResult> SendAsync(PushMessage message, CancellationToken cancellationToken = default)
    {
        // Its own scope: the push goes out from inside the save of the caller's unit of work.
        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<NotificationZns>().MessageAsync(message, cancellationToken) is { } zns)
        {
            outbox.Enqueue(zns);
            return DeliveryResult.Sent(zns.TrackingId);
        }

        // Nothing to ring (an Owner, no phone number, no template) is no failure: the notification is in the list.
        logger.LogDebug("Notification {Type} to {RecipientId} rings no phone", message.Type, message.RecipientAccountId);
        return DeliveryResult.Sent(null);
    }
}
