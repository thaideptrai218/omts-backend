using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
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

    /// <summary>
    /// Renews the token now because Zalo refused <paramref name="refused"/>; the new token, or null when it could not be renewed. A token that is already newer than the refused one (another send renewed it
    /// meanwhile) is returned as it is, so one refusal does not spend the refresh token twice.
    /// </summary>
    Task<string?> RenewAsync(string? refused, CancellationToken cancellationToken);

    /// <summary>A send worked: an earlier failure is over, so the next one is told again.</summary>
    Task ReportSuccessAsync(CancellationToken cancellationToken);

    /// <summary>A send was refused for its credentials and renewing did not help: the Owners are told, once until a send works again.</summary>
    Task ReportAuthFailureAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Keeps the access of the Official Account alive: the pair of tokens is stored (<see cref="ZnsCredential"/>, protected with Data Protection), renewed through the refresh token before it runs out
/// (<see cref="RefreshIfDueAsync"/>, called by a background service) or when Zalo refuses it, and every new refresh token replaces the old one at once because Zalo accepts each only once. A refresh token Zalo
/// rejects is forgotten and remembered by its hash, so it is not tried again until the configuration holds another. One server is assumed: two servers renewing together would use the same refresh token twice.
/// The keys of Data Protection must outlive the server (<c>DataProtection:KeysPath</c>); a stored token that cannot be read is treated as missing and the configuration is used.
/// </summary>
internal sealed class ZnsTokenService(
    IServiceScopeFactory scopes, IOptions<ZnsOptions> options, IOptions<ZaloOptions> zalo, IZnsTokenRefresher refresher, IDataProtectionProvider protection, TimeProvider timeProvider,
    ILogger<ZnsTokenService> logger) : IZnsAccessTokens
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RenewAhead = TimeSpan.FromHours(3);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IDataProtector _protector = protection.CreateProtector("OMTS.Zns.Credentials.v1");

    public async Task<string?> GetAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var row = await db.ZnsCredentials.AsNoTracking().FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
        if (Valid(row) is { } stored)
        {
            return stored;
        }

        if (CanRenew(row) && await RenewAsync(null, cancellationToken) is { } renewed)
        {
            return renewed;
        }

        return string.IsNullOrWhiteSpace(options.Value.AccessToken) ? null : options.Value.AccessToken.Trim();
    }

    public async Task<string?> RenewAsync(string? refused, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
            var row = await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
            // Another send renewed it while this one waited: use that token instead of spending the refresh token again.
            if (Valid(row) is { } current && current != refused)
            {
                return current;
            }

            var refreshToken = RefreshTokenOf(row);
            var secret = string.IsNullOrWhiteSpace(options.Value.SecretKey) ? zalo.Value.AppSecret : options.Value.SecretKey;
            if (refreshToken is null || string.IsNullOrWhiteSpace(options.Value.AppId) || string.IsNullOrWhiteSpace(secret) || Hash(refreshToken) == row?.RejectedRefreshTokenHash)
            {
                return null;
            }

            var result = await refresher.RefreshAsync(options.Value.AppId.Trim(), secret, refreshToken, cancellationToken);
            if (!result.Succeeded)
            {
                if (result.Rejected)
                {
                    logger.LogError("The refresh token of the Zalo Official Account was refused ({Error}): a new one has to be put in {Section}:RefreshToken", result.Error, ZnsOptions.SectionName);
                    // Forgotten, so a token put in the configuration is used next; remembered by its hash, so this one is not tried again.
                    row = await EnsureRowAsync(db, row, cancellationToken);
                    (row.AccessToken, row.AccessTokenExpiresAt, row.RefreshToken, row.RejectedRefreshTokenHash) = (null, null, null, Hash(refreshToken));
                    await ReportAsync(db, scope.ServiceProvider, row, cancellationToken);
                }

                return null;
            }

            // The new pair is the only copy of a refresh token Zalo accepts once: it is saved whatever happens to the request, and again after a conflict.
            await SaveRenewedAsync(db, result);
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
            await RenewAsync(null, cancellationToken);
        }
    }

    public async Task ReportSuccessAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
            if (await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey && c.AuthFailureNotifiedAt != null, cancellationToken) is { } row)
            {
                row.AuthFailureNotifiedAt = null;
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReportAuthFailureAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
            var row = await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
            await ReportAsync(db, scope.ServiceProvider, row, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The stored access token while it lasts; null when there is none, it ran out, or it cannot be read.</summary>
    private string? Valid(ZnsCredential? row) =>
        row is not null && (row.AccessTokenExpiresAt is null || row.AccessTokenExpiresAt > timeProvider.GetUtcNow() + Margin) ? Unprotect(row.AccessToken) : null;

    /// <summary>The refresh token to use: the stored one, else the one of the configuration.</summary>
    private string? RefreshTokenOf(ZnsCredential? row) =>
        Unprotect(row?.RefreshToken) ?? (string.IsNullOrWhiteSpace(options.Value.RefreshToken) ? null : options.Value.RefreshToken.Trim());

    private bool CanRenew(ZnsCredential? row) =>
        RefreshTokenOf(row) is { } token && !string.IsNullOrWhiteSpace(options.Value.AppId) && Hash(token) != row?.RejectedRefreshTokenHash;

    private string? Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(stored);
        }
        catch (CryptographicException exception)
        {
            logger.LogWarning(exception, "A stored Zalo ZNS credential cannot be read (the Data Protection keys changed?): the configuration is used instead");
            return null;
        }
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task SaveRenewedAsync(OmtsDbContext db, ZnsTokenRefresh result)
    {
        for (var attempt = 1; ; attempt++)
        {
            var row = await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, CancellationToken.None);
            if (row is null)
            {
                row = new ZnsCredential();
                db.ZnsCredentials.Add(row);
            }

            var now = timeProvider.GetUtcNow();
            (row.AccessToken, row.AccessTokenExpiresAt, row.RefreshToken, row.UpdatedAt, row.AuthFailureNotifiedAt, row.RejectedRefreshTokenHash) =
                (_protector.Protect(result.AccessToken!), now.AddSeconds(result.ExpiresInSeconds), _protector.Protect(result.RefreshToken!), now, null, null);
            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }
            catch (DbUpdateException exception) when (attempt < 3)
            {
                // Another write got in (the row version, or the row made meanwhile): read the row again and put the new pair on it.
                logger.LogWarning(exception, "Saving the renewed Zalo ZNS token met another write; trying again");
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task<ZnsCredential> EnsureRowAsync(OmtsDbContext db, ZnsCredential? row, CancellationToken cancellationToken)
    {
        if (row is not null)
        {
            return row;
        }

        row = await db.ZnsCredentials.FirstOrDefaultAsync(c => c.Key == ZnsCredential.OfficialAccountKey, cancellationToken);
        if (row is null)
        {
            row = new ZnsCredential();
            db.ZnsCredentials.Add(row);
        }

        return row;
    }

    // The Owners are told once: the row remembers it until a refresh or a send works again. Called with the gate held, so two failures cannot both insert the row or both tell.
    private async Task ReportAsync(OmtsDbContext db, IServiceProvider services, ZnsCredential? row, CancellationToken cancellationToken)
    {
        logger.LogError("Zalo refused the credentials of the Official Account that sends ZNS; invitations are not rung to phones until they are renewed");
        row = await EnsureRowAsync(db, row, cancellationToken);
        if (row.AuthFailureNotifiedAt is not null)
        {
            await db.SaveChangesAsync(cancellationToken);
            return;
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
