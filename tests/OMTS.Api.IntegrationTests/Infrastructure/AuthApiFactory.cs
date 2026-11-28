using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;
using OMTS.Infrastructure;
using OMTS.Infrastructure.Persistence;
using OMTS.Infrastructure.Zalo;

namespace OMTS.Api.IntegrationTests.Infrastructure;

/// <summary>Runs the real API with an in-memory database, a test signing key and test-only endpoints.</summary>
public class AuthApiFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"omts-auth-{Guid.NewGuid()}";

    // One root for every factory, so every host a factory builds (KestrelApiFactory builds two) sees the same
    // database by name. A root per factory would make EF build an internal service provider per factory.
    private static readonly InMemoryDatabaseRoot DatabaseRoot = new();

    // Generated per test host so no key-like literal is committed (gitleaks).
    private readonly string _signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    /// <summary>Folder of the Local storage provider for this host; deleted with the host.</summary>
    public string StorageRoot { get; } = Path.Combine(Path.GetTempPath(), $"omts-files-{Guid.NewGuid():N}");

    /// <summary>Every log line the host wrote.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>Required in every environment (the host does not start without an absolute http(s) URL); the value of appsettings.Development.json.</summary>
    public const string PublicBaseUrlKey = "Provenance:PublicBaseUrl";

    public const string PublicBaseUrl = "http://localhost:3000";

    /// <summary>The setting that turns the gates of the work-day plans on or off.</summary>
    public const string WorkPlanRequireKey = "WorkPlans:RequirePlan";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:SigningKey", _signingKey);
        builder.UseSetting(PublicBaseUrlKey, PublicBaseUrl);
        builder.UseSetting("Storage:Local:RootPath", StorageRoot);
        builder.UseSetting("Storage:Local:SigningKey", _signingKey);
        // Every test client shares one IP; RateLimitTests lowers these to check the limiter itself.
        builder.UseSetting("RateLimits:CodeRequestsPerMinute", "100000");
        builder.UseSetting("RateLimits:LoginsPerMinute", "100000");
        builder.UseSetting("RateLimits:EmployeeAppLoginsPerMinute", "100000");
        builder.UseSetting("RateLimits:EmployeeLoginCodesPerMinute", "100000");
        builder.UseSetting("RateLimits:ProvenancePagesPerMinute", "100000");
        builder.UseSetting("RateLimits:WaterRecognitionsPerHour", "100000");
        builder.UseSetting("RateLimits:ZoneMapScansPerHour", "100000");
        builder.UseSetting("RateLimits:RaftFormScansPerHour", "100000");
        // Background jobs never run on their own in tests; tests call them directly.
        builder.UseSetting("Jobs:ZoneLicenseReminder:CatchUpOnStart", "false");
        builder.UseSetting("Jobs:WaterMeasurementOverdue:CatchUpOnStart", "false");
        builder.UseSetting("Jobs:EmploymentEnd:CatchUpOnStart", "false");
        builder.UseSetting("Jobs:HarvestLotAutoClose:CatchUpOnStart", "false");
        builder.UseSetting("Jobs:OrphanFileCleanup:Enabled", "false");
        builder.UseSetting("Checkout:ReportRetryEnabled", "false");
        // The check-in and recording gates of the work-day plans are off by default in tests, so the older suites that record work without a plan keep their meaning; WorkDayPlanGateTests turns them on.
        builder.UseSetting(WorkPlanRequireKey, "false");
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureServices((context, services) =>
        {
            // User-secrets may select Graph for local phone testing. Keep fake test tokens off the network,
            // while preserving explicit unset-provider tests and non-Development startup checks.
            if (context.HostingEnvironment.EnvironmentName == "Development" && context.Configuration["Zalo:Provider"] == "Graph")
            {
                services.PostConfigure<ZaloOptions>(options => options.Provider = ZaloOptions.FakeProvider);
            }
            services.RemoveAll<DbContextOptions<OmtsDbContext>>();
            services.AddDbContext<OmtsDbContext>((provider, options) => options
                .UseInMemoryDatabase(_databaseName, DatabaseRoot)
                .AddOmtsInterceptors(provider));

            services.UseStubAddressServices();
            services.AddControllers().AddApplicationPart(typeof(AuthApiFactory).Assembly);
        });
    }

    /// <summary>Lets a helper given only the client reach this host's database (<see cref="TestHosts"/>).</summary>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        // The first call of a host builds the API description (Swagger), which takes more than the 100 seconds of a default client on a busy CI runner.
        client.Timeout = TimeSpan.FromMinutes(10);
        TestHosts.Register(client, Services);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(StorageRoot))
        {
            Directory.Delete(StorageRoot, recursive: true);
        }
    }

    public async Task<Account> AddAccountAsync(
        string username,
        string password,
        SubjectType subjectType = SubjectType.CooperativeOwner,
        Action<Account>? configure = null)
    {
        var hasher = Services.GetRequiredService<IPasswordHasher>();
        var account = new Account
        {
            Username = username,
            DisplayName = username,
            PasswordHash = hasher.Hash(password),
            SubjectType = subjectType,
            PhoneNumber = AcsTestKit.NewPhone(),
            PhoneVerifiedAt = DateTimeOffset.UtcNow,
            StatusId = StatusIds.Account.Active,
        };
        configure?.Invoke(account);

        await UseDbAsync(db => db.Accounts.Add(account));
        return account;
    }

    public async Task<FarmingZone> AddZoneAsync(string code)
    {
        var zone = new FarmingZone { Code = code, Name = $"Zone {code}" };
        await UseDbAsync(db => db.FarmingZones.Add(zone));
        return zone;
    }

    /// <summary>
    /// Grants the fixed <paramref name="role"/> in <paramref name="zone"/>, or in All zones when null, with the real
    /// rights of the §I.4.4 matrix (BR-FARM-07).
    /// </summary>
    public Task<AccessGrant> GrantAsync(Account account, StaffRole role, FarmingZone? zone, Action<AccessGrant>? configure = null) =>
        FixedRoleTestKit.GrantAsync(this, account, role, zone?.Id, configure: configure);

    /// <summary>Runs a change through a fresh context and saves it, as UC11/UC12 would.</summary>
    public async Task UseDbAsync(Action<OmtsDbContext> change)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        change(db);
        await db.SaveChangesAsync();
    }

    public async Task UpdateAsync<T>(Guid id, Action<T> change) where T : class
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var entity = await db.Set<T>().FindAsync(id) ?? throw new InvalidOperationException($"{typeof(T).Name} {id} not found.");
        change(entity);
        await db.SaveChangesAsync();
    }
}
