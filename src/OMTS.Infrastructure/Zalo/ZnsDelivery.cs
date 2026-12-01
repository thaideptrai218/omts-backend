using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OMTS.Application.Common.Interfaces.Messaging;

namespace OMTS.Infrastructure.Zalo;

/// <summary>
/// The ZNS messages waiting to go out (<see cref="IZnsOutbox"/>): an in-process queue read by <see cref="ZnsDeliveryHostedService"/>, so the request that invited someone returns without waiting for Zalo. A message
/// still queued when the server stops is lost; the notice in the Mini App stays.
/// </summary>
internal sealed class ZnsQueue : IZnsOutbox
{
    private const int Capacity = 1000;
    private readonly Channel<ZnsMessage> _channel = Channel.CreateBounded<ZnsMessage>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public ChannelReader<ZnsMessage> Reader => _channel.Reader;

    public void Enqueue(ZnsMessage message) => _channel.Writer.TryWrite(message);
}

/// <summary>Sends the queued ZNS messages one by one; a message that fails for a reason that may pass (Zalo down) is tried again twice, any other failure is logged and dropped.</summary>
internal sealed class ZnsDeliveryHostedService(ZnsQueue queue, IServiceScopeFactory scopes, ILogger<ZnsDeliveryHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan[] RetryAfter = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var message in queue.Reader.ReadAllAsync(stoppingToken))
            {
                await DeliverAsync(message, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The server is stopping.
        }
    }

    private static bool Transient(string? code) => code == "UNAVAILABLE" || code is not null && code.StartsWith("HTTP_5", StringComparison.Ordinal);

    private async Task DeliverAsync(ZnsMessage message, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<IZnsSender>().SendAsync(message, cancellationToken);
                if (result.Succeeded)
                {
                    return;
                }

                logger.LogWarning("The ZNS message {Tracking} was not sent: {Error}", message.TrackingId, result.ErrorCode);
                if (!Transient(result.ErrorCode) || attempt >= RetryAfter.Length)
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "The ZNS message {Tracking} failed", message.TrackingId);
                if (attempt >= RetryAfter.Length)
                {
                    return;
                }
            }

            await Task.Delay(RetryAfter[attempt], cancellationToken);
        }
    }
}

/// <summary>Renews the access token of the Official Account before it runs out, every ten minutes (<see cref="ZnsTokenService.RefreshIfDueAsync"/>); does nothing without a refresh token.</summary>
internal sealed class ZnsTokenRefreshHostedService(ZnsTokenService tokens, ILogger<ZnsTokenRefreshHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                await tokens.RefreshIfDueAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "The check of the Zalo Official Account token failed");
            }
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
