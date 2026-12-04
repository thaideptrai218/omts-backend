using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Auth;

/// <summary>
/// The account Zalo makes for an employee has no grant: every read of the cooperative's data that takes no id answers 403 to it or, for the zones, an empty list, and what it may read is the person's own or public
/// reference data. A new route that is open to any signed-in account shows up here and has to be looked at. (Routes with an id are checked by the services of each record; the development-only routes are left out.)
/// </summary>
public class EmployeeAccountReachTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    // Reads with no id that a signed-in account with no grant may make, each about the account itself or public reference data.
    private static readonly string[] Open =
    [
        "api/administrative-units/provinces", "api/me", "api/me/permissions", "api/me/profile", "api/me/notifications", "api/me/notification-preferences",
        "api/me/work-day-invitations", "api/me/attendance-qr", "api/me/devices", "api/banks",
        // The zones are filtered by the zones the account holds: with no grant they answer with an empty list.
        "api/zones", "api/zones/lookup", "api/zones/map",
    ];

    [Fact]
    public async Task An_employee_account_with_no_grant_reads_only_what_is_its_own()
    {
        var phone = NewPhone();
        var employee = new Employee { Code = "NV" + NewCode()[..8], FullName = "Employee " + phone, PhoneNumber = phone, StatusId = StatusIds.Employee.Working };
        await factory.UseDbAsync(db => db.Employees.Add(employee));
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/zalo/link", new
        {
            zaloAccessToken = "fake:" + NewCode(), phoneToken = "fake:" + phone, clientType = "Mobile", deviceName = "test",
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await response.Content.ReadFromJsonAsync<JsonElement>();
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());

        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
            .Select(e => e.RoutePattern.RawText!.Trim('/'))
            .Where(r => r.StartsWith("api/", StringComparison.Ordinal) && !r.Contains('{') && !r.Contains("/auth/") && !r.Contains("public") && !r.StartsWith("api/dev/", StringComparison.Ordinal))
            .Distinct().Order().ToList();
        var reachable = new List<string>();
        foreach (var route in routes)
        {
            if ((await client.GetAsync("/" + route)).StatusCode == HttpStatusCode.OK)
            {
                reachable.Add(route);
            }
        }

        Assert.Equal(Open.Order(), reachable);
    }
}
