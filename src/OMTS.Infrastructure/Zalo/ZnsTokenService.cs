using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Platform;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Infrastructure.Zalo;

/// <summary>The access token of the Official Account that sends ZNS, and what to do when Zalo refuses it.</summary>
internal interface IZnsAccessTokens
{
    /// <summary>A token to send with: the stored one while it lasts, a renewed one when it ran out, else the fixed one of the configuration; null when there is none.</summary>
    Task<string?> GetAsync(CancellationToken cancellationToken);

    /// <summary>Renews the token now (Zalo refused it); the new token, or null when it could not be renewed.</summary>
    Task<string?> RenewAsync(CancellationToken cancellationToken);

    /// <summary>A send worked: an earlier failure is over, so the next one is told again.</summary>
    Task ReportSuccessAsync(CancellationToken cancellationToken);

    /// <summary>A send was refused for its credentials and renewing did not help: the Owners are told, once until a send works again.</summary>
    Task ReportAuthFailureAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Keeps the access of the Official Account alive: the pair of tokens is stored (<see cref="ZnsCredential"/>), renewed through the refresh token before it runs out (<see cref="RefreshIfDueAsync"/>, called by a
/// background service) or when Zalo refuses it, and every new refresh token replaces the old one at once because Zalo accepts each only once. One server is assumed: two servers renewing together would use the same refresh token twice.
/// </summary>
internal sealed class ZnsTokenService(
    IServiceScopeFactory scopes, IOptions<ZnsOptions> options, IOptions<ZaloOptions> zalo, IZnsTokenRefresher refresher, TimeProvider timeProvider, ILogger<ZnsTokenService> logger) : IZnsAccessTokens
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RenewAhead = TimeSpan.FromHours(3);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<string?> GetAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var row = await db.ZnsCredentials.AsNoTracking().FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
        if (row?.AccessToken is { Length: > 0 } stored && (row.AccessTokenExpiresAt is null || row.AccessTokenExpiresAt > timeProvider.GetUtcNow() + Margin))
        {
            return stored;
        }

        if (CanRenew(row) && await RenewAsync(cancellationToken) is { } renewed)
        {
            return renewed;
        }

        return string.IsNullOrWhiteSpace(options.Value.AccessToken) ? null : options.Value.AccessToken.Trim();
    }

    public async Task<string?> RenewAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
            var row = await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
            var refreshToken = row?.RefreshToken is { Length: > 0 } stored ? stored : options.Value.RefreshToken.Trim();
            var secret = string.IsNullOrWhiteSpace(options.Value.SecretKey) ? zalo.Value.AppSecret : options.Value.SecretKey;
            if (refreshToken.Length == 0 || string.IsNullOrWhiteSpace(options.Value.AppId) || string.IsNullOrWhiteSpace(secret))
            {
                return null;
            }

            var result = await refresher.RefreshAsync(options.Value.AppId.Trim(), secret, refreshToken, cancellationToken);
            if (!result.Succeeded)
            {
                if (result.Rejected)
                {
                    logger.LogError("The refresh token of the Zalo Official Account was refused ({Error}): a new one has to be put in {Section}:RefreshToken", result.Error, ZnsOptions.SectionName);
                    await ReportAsync(db, scope.ServiceProvider, row, cancellationToken);
                }

                return null;
            }

            var now = timeProvider.GetUtcNow();
            if (row is null)
            {
                row = new ZnsCredential();
                db.ZnsCredentials.Add(row);
            }

            (row.AccessToken, row.AccessTokenExpiresAt, row.RefreshToken, row.UpdatedAt, row.AuthFailureNotifiedAt) =
                (result.AccessToken, now.AddSeconds(result.ExpiresInSeconds), result.RefreshToken, now, null);
            await db.SaveChangesAsync(cancellationToken);
            return result.AccessToken;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Renews the token when it runs out within three hours (or is not there although a refresh token is); a background service calls it every few minutes.</summary>
    public async Task RefreshIfDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var row = await db.ZnsCredentials.AsNoTracking().FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
        if (CanRenew(row) && (row?.AccessTokenExpiresAt is not { } expires || expires - timeProvider.GetUtcNow() < RenewAhead))
        {
            await RenewAsync(cancellationToken);
        }
    }

    public async Task ReportSuccessAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        if (await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey && c.AuthFailureNotifiedAt != null, cancellationToken) is { } row)
        {
            row.AuthFailureNotifiedAt = null;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task ReportAuthFailureAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var row = await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
        await ReportAsync(db, scope.ServiceProvider, row, cancellationToken);
    }

    private bool CanRenew(ZnsCredential? row) =>
        (row?.RefreshToken is { Length: > 0 } || !string.IsNullOrWhiteSpace(options.Value.RefreshToken)) && !string.IsNullOrWhiteSpace(options.Value.AppId);

    // The Owners are told once: the row remembers it until a refresh or a send works again.
    private async Task ReportAsync(OmtsDbContext db, IServiceProvider services, ZnsCredential? row, CancellationToken cancellationToken)
    {
        logger.LogError("Zalo refused the credentials of the Official Account that sends ZNS; invitations are not rung to phones until they are renewed");
        if (row?.AuthFailureNotifiedAt is not null)
        {
            return;
        }

        if (row is null)
        {
            row = new ZnsCredential();
            db.ZnsCredentials.Add(row);
        }

        row.AuthFailureNotifiedAt = timeProvider.GetUtcNow();
        var owners = await services.GetRequiredService<IAccountRepository>().ListActiveOwnerIdsAsync(cancellationToken);
        await services.GetRequiredService<INotificationDispatcher>().NotifyAsync(
            owners,
            new NotificationContent(
                NotificationTypes.ZnsAuthFailed, "Zalo ZNS không đăng nhập được",
                UserMessages.MiniAppNotification("Zalo từ chối mã truy cập của Official Account gửi ZNS nên lời mời làm việc chưa được báo vào điện thoại. Hãy cập nhật refresh token của Official Account trong cấu hình máy chủ.")),
            cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}
