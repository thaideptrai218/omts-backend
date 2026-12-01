using System.Reflection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Entities.Platform;
using OMTS.Infrastructure.Persistence;
using OMTS.Infrastructure.Zalo;

namespace OMTS.Api.IntegrationTests.Auth;

/// <summary>The access of the Official Account that sends ZNS: renewed through the refresh token, kept protected in the database, a rejected refresh token forgotten, the Owners told once.</summary>
public class ZnsTokenServiceTests
{
    private sealed class Refresher : IZnsTokenRefresher
    {
        public Queue<ZnsTokenRefresh> Answers { get; } = [];
        public List<string> Used { get; } = [];

        public Task<ZnsTokenRefresh> RefreshAsync(string appId, string secretKey, string refreshToken, CancellationToken cancellationToken)
        {
            Used.Add(refreshToken);
            return Task.FromResult(Answers.Dequeue());
        }
    }

    private sealed class Notices : INotificationDispatcher
    {
        public List<string> Types { get; } = [];

        public Task NotifyAsync(IReadOnlyCollection<Guid> recipientAccountIds, NotificationContent content, CancellationToken cancellationToken)
        {
            Types.Add(content.Type);
            return Task.CompletedTask;
        }
    }

    /// <summary>An <see cref="IAccountRepository"/> that knows one Owner and nothing else.</summary>
    private class OwnersOnly : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IAccountRepository.ListActiveOwnerIdsAsync) ? Task.FromResult<IReadOnlyList<Guid>>([Guid.NewGuid()]) : throw new NotSupportedException(targetMethod.Name);
    }

    private sealed class Harness
    {
        public ZnsOptions Options { get; } = new() { AppId = "app-1", SecretKey = "secret-1", RefreshToken = "config-1" };
        public Refresher Refresher { get; } = new();
        public Notices Notices { get; } = new();
        public ServiceProvider Provider { get; }
        public ZnsTokenService Service => Provider.GetRequiredService<ZnsTokenService>();

        public Harness()
        {
            var name = Guid.NewGuid().ToString();
            var services = new ServiceCollection();
            services.AddDbContext<OmtsDbContext>(o => o.UseInMemoryDatabase(name));
            services.AddSingleton<IAccountRepository>(DispatchProxy.Create<IAccountRepository, OwnersOnly>());
            services.AddSingleton<INotificationDispatcher>(Notices);
            services.AddSingleton<IZnsTokenRefresher>(Refresher);
            services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
            services.AddSingleton<IOptions<ZnsOptions>>(Microsoft.Extensions.Options.Options.Create(Options));
            services.AddSingleton<IOptions<ZaloOptions>>(Microsoft.Extensions.Options.Options.Create(new ZaloOptions()));
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<Microsoft.Extensions.Logging.ILogger<ZnsTokenService>>(NullLogger<ZnsTokenService>.Instance);
            services.AddSingleton<ZnsTokenService>();
            Provider = services.BuildServiceProvider();
        }

        public async Task<ZnsCredential?> RowAsync()
        {
            await using var scope = Provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OmtsDbContext>().ZnsCredentials.AsNoTracking().FirstOrDefaultAsync();
        }
    }

    private static ZnsTokenRefresh Renewed(string access, string refresh) => new(true, access, refresh, 90_000, false, null);

    private static readonly ZnsTokenRefresh Refused = new(false, null, null, 0, true, "-118");

    [Fact]
    public async Task The_configured_refresh_token_starts_it_and_the_new_pair_is_kept_protected_and_used_until_it_runs_out()
    {
        var h = new Harness();
        h.Refresher.Answers.Enqueue(Renewed("access-2", "refresh-2"));

        var first = await h.Service.GetAsync(default);
        var again = await h.Service.GetAsync(default);

        Assert.Equal(("access-2", "access-2"), (first, again));
        Assert.Equal(["config-1"], h.Refresher.Used);
        var row = await h.RowAsync();
        Assert.NotEqual("access-2", row!.AccessToken);
        Assert.NotEqual("refresh-2", row.RefreshToken);
        Assert.NotNull(row.AccessTokenExpiresAt);
    }

    [Fact]
    public async Task A_refresh_token_zalo_rejects_is_forgotten_and_not_tried_again_until_the_configuration_holds_another_and_the_owners_are_told_once()
    {
        var h = new Harness();
        h.Refresher.Answers.Enqueue(Refused);

        Assert.Null(await h.Service.RenewAsync(null, default));
        Assert.Null(await h.Service.RenewAsync(null, default));
        await h.Service.ReportAuthFailureAsync(default);

        var rejected = await h.RowAsync();
        Assert.Equal((null, null), (rejected!.RefreshToken, rejected.AccessToken));
        Assert.NotNull(rejected.RejectedRefreshTokenHash);
        Assert.Equal(["config-1"], h.Refresher.Used);
        Assert.Equal([NotificationTypes.ZnsAuthFailed], h.Notices.Types);

        h.Options.RefreshToken = "config-2";
        h.Refresher.Answers.Enqueue(Renewed("access-3", "refresh-3"));

        Assert.Equal("access-3", await h.Service.RenewAsync(null, default));
        Assert.Equal(["config-1", "config-2"], h.Refresher.Used);
        Assert.Null((await h.RowAsync())!.RejectedRefreshTokenHash);
        Assert.Null((await h.RowAsync())!.AuthFailureNotifiedAt);
    }

    [Fact]
    public async Task A_token_newer_than_the_refused_one_is_used_without_spending_the_refresh_token_again()
    {
        var h = new Harness();
        h.Refresher.Answers.Enqueue(Renewed("access-2", "refresh-2"));
        Assert.Equal("access-2", await h.Service.RenewAsync("access-1", default));

        // A second send that was refused with the old token meets the renewed one.
        var second = await h.Service.RenewAsync("access-1", default);

        Assert.Equal("access-2", second);
        Assert.Single(h.Refresher.Used);
    }
}
