using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Runs the real API on a real SQL Server database (rowversion, constraints, transactions), for the
/// behaviour the in-memory provider cannot show. Use only from <see cref="SqlServerFactAttribute"/> tests.
/// </summary>
public sealed class SqlServerApiFactory(SqlServerTestDatabase database, IReadOnlyDictionary<string, string?>? settings = null)
    : WebApplicationFactory<Program>
{
    private readonly string _signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));

    /// <summary>Every log line the host wrote, to check that secrets and duplicate values stay out of the logs.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>Lets a helper given only the client reach this host's database (<see cref="TestHosts"/>).</summary>
    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        // The first call of a host builds the API description (Swagger), which takes more than the 100 seconds of a default client on a busy CI runner.
        client.Timeout = TimeSpan.FromMinutes(10);
        TestHosts.Register(client, Services);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Added last, so it wins over a developer's user-secrets.
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:OmtsDb"] = database.ConnectionString,
            ["Jwt:SigningKey"] = _signingKey,
            ["RateLimits:CodeRequestsPerMinute"] = "100000",
            ["RateLimits:LoginsPerMinute"] = "100000",
            ["RateLimits:EmployeeAppLoginsPerMinute"] = "100000",
            ["RateLimits:EmployeeLoginCodesPerMinute"] = "100000",
            ["RateLimits:ProvenancePagesPerMinute"] = "100000",
            ["Jobs:ZoneLicenseReminder:CatchUpOnStart"] = "false",
            ["Jobs:WaterMeasurementOverdue:CatchUpOnStart"] = "false",
            ["Jobs:EmploymentEnd:CatchUpOnStart"] = "false",
            ["Jobs:HarvestLotAutoClose:CatchUpOnStart"] = "false",
            ["Jobs:OrphanFileCleanup:Enabled"] = "false",
            ["Checkout:ReportRetryEnabled"] = "false",
            [AuthApiFactory.WorkPlanRequireKey] = "false",
            [AuthApiFactory.PublicBaseUrlKey] = AuthApiFactory.PublicBaseUrl,
        }.Concat(settings ?? new Dictionary<string, string?>())));
        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        // The test seams of this assembly (TestOnlyLegacyCycleController starts a cycle the old way, which the public routes no longer do since the nursery change of 12-13/11/2026), as AuthApiFactory loads them.
        builder.ConfigureTestServices(services =>
        {
            services.UseStubAddressServices();
            services.AddControllers().AddApplicationPart(typeof(AuthApiFactory).Assembly);
        });
    }

    public async Task<Account> AddAccountAsync(string username, string password, SubjectType subjectType = SubjectType.CooperativeOwner)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var account = new Account
        {
            Username = username,
            DisplayName = username,
            PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(password),
            SubjectType = subjectType,
            StatusId = StatusIds.Account.Active,
        };
        if (subjectType == SubjectType.CooperativeOwner)
        {
            // The phone gate of ACCOUNT-02.1 holds for the Owner too: an Owner who works has verified it.
            account.PhoneNumber = AcsTestKit.NewPhone();
            account.PhoneVerifiedAt = DateTimeOffset.UtcNow;
        }

        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }
}
