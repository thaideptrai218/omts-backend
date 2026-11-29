using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Purchasing;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Models;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.Sales.PurchaseRequests;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Platform;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using OMTS.Infrastructure.Messaging;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>A logged-in trader with the profile registration links to the account.</summary>
public sealed record TraderActor(HttpClient Client, Account Account, Customer Profile);

/// <summary>SALE-01 to SALE-03 helpers: the routes of a request, and what they leave in the database.</summary>
public static class PurchaseRequestTestKit
{
    private const string Mine = "/api/me/purchase-requests";

    /// <summary>Read when called, never at test discovery: a run may cross midnight in UTC+7.</summary>
    public static DateOnly Today => TimeProvider.System.Today();

    public static async Task<TraderActor> TraderAsync(this AuthApiFactory factory, string? name = null, Action<Customer>? configure = null)
    {
        var (account, profile) = await factory.LinkedProfileAsync(name, configure);
        return new TraderActor(await factory.LoginAsync(account.Username), account, profile);
    }

    public static Task<HttpResponseMessage> PostRequestAsync(this HttpClient trader, Guid? productId, int? cages = 100, DateOnly? pickupDate = null, string? note = null) =>
        trader.PostAsJsonAsync(Mine, new { productId, requestedCages = cages, pickupDate = pickupDate ?? Today.AddDays(2), note });

    /// <summary>Places a request and answers its view.</summary>
    public static async Task<JsonElement> PlaceAsync(this HttpClient trader, Guid productId, int cages = 100, DateOnly? pickupDate = null, string? note = null) =>
        (await (await trader.PostRequestAsync(productId, cages, pickupDate, note)).ReadAsync(HttpStatusCode.Created)).GetProperty("request");

    /// <summary>
    /// Accepting needs a staffing plan whose staff agreed (decision of 25/11/2026, as on 31/10/2026), so an answer the Owner could give first puts one in
    /// place the short way, for the cages and the date it accepts: the staffing rules have their own tests. A stale row version, or a
    /// request no longer to be answered, is left as it is, so its refusal is still what the test sees.
    /// </summary>
    public static async Task<HttpResponseMessage> AcceptAsync(this HttpClient owner, JsonElement request, int? cages = null, DateOnly? pickupDate = null, bool? payLater = false, string? note = null)
    {
        var accepted = cages ?? request.GetProperty("requestedCages").GetInt32();
        var pickup = pickupDate ?? Today.AddDays(2);
        var rowVersion = request.RowVersion();
        if (accepted > 0 && accepted <= request.GetProperty("requestedCages").GetInt32() && pickup >= Today)
        {
            rowVersion = await StaffAsync(owner, request.Id(), accepted, pickup, rowVersion);
        }

        return await owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/accept", new
        {
            acceptedCages = cages ?? request.GetProperty("requestedCages").GetInt32(),
            pickupDate = pickup,
            payLaterAgreed = payLater,
            note,
            rowVersion,
        });
    }

    /// <summary>
    /// Puts in place what an accept checks of the staffing (SALE-03, decision of 31/10/2026): an approved work day plan of the Owner on a raft
    /// in use, and one staff member with an active account who agreed to the shift of today, enough for <paramref name="cages"/>. Answers the
    /// new row version, or <paramref name="rowVersion"/> unchanged when it is stale or the request is no longer awaiting a response.
    /// </summary>
    public static async Task<string> StaffAsync(HttpClient owner, Guid requestId, int cages, DateOnly pickup, string rowVersion)
    {
        var identity = await owner.GetAsync("/api/me");
        if (!identity.IsSuccessStatusCode) return rowVersion;
        var ownerId = (await identity.ReadAsync(HttpStatusCode.OK)).GetProperty("accountId").GetGuid();
        return await StaffAsync(TestHosts.ServicesOf(owner), ownerId, requestId, cages, pickup, rowVersion);
    }

    public static async Task<string> StaffAsync(IServiceProvider services, Guid ownerId, Guid requestId, int cages, DateOnly pickup, string rowVersion)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var day = scope.ServiceProvider.GetRequiredService<TimeProvider>().Today();
        var row = await db.PurchaseRequests.FirstAsync(r => r.Id == requestId);
        if (Convert.ToBase64String(row.RowVersion) != rowVersion || row.StatusId != StatusIds.PurchaseRequest.AwaitingResponse)
        {
            return rowVersion;
        }

        var cooperative = await db.Cooperatives.FirstOrDefaultAsync() ?? db.Cooperatives.Add(new Cooperative { FullName = "HTX Trung Nam" }).Entity;
        var zone = new FarmingZone { CooperativeId = cooperative.Id, Code = NewCode(), Name = "Zone of the plan" };
        var raft = new Raft { Zone = zone, Code = NewCode() };
        var job = new JobType { Name = NewCode() };
        var staff = new Account
        {
            Username = "s" + NewCode(),
            DisplayName = "Staff of the plan",
            PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(Guid.NewGuid().ToString("N")),
            SubjectType = SubjectType.Staff,
            StatusId = StatusIds.Account.Active,
        };
        var employee = new Employee { Cooperative = cooperative, FullName = "Staff of the plan", Account = staff };
        db.AddRange(zone, raft, job, staff, employee);
        db.Add(new WorkDayPlan
        {
            CreatorAccountId = ownerId, ResponsibleAccountId = ownerId, Raft = raft, JobType = job, WorkDate = day, PurchaseRequestId = requestId,
            ClientOperationId = Guid.NewGuid(),
        });
        db.Add(new PurchaseShiftInvitation { PurchaseRequestId = requestId, Employee = employee, Approved = true, RespondedAt = DateTimeOffset.UtcNow, ReservedWorkDate = day });
        await AddStaffedHarvestAsync(db, ownerId, requestId, zone, raft, cages, day);
        row.PlannedCages = cages;
        row.WorkDate = day;
        row.PlannedPickupDate = pickup;
        row.CagesPerEmployeePerDay = cages;
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // A parallel answer or cancel changed the request first: the accept goes out on the version read, and loses as a stale form would.
            return rowVersion;
        }

        return Convert.ToBase64String(row.RowVersion);
    }

    /// <summary>
    /// Owner decision of 29/11/2026: accepting needs the harvest work day plan of the request with enough people. Puts one in place the short way, on a new raft, for a test
    /// that staffs and accepts the request itself; the rules of that plan have their own tests.
    /// </summary>
    public static async Task PlanHarvestAsync(HttpClient owner, Guid requestId)
    {
        var ownerId = (await (await owner.GetAsync("/api/me")).ReadAsync(HttpStatusCode.OK)).GetProperty("accountId").GetGuid();
        using var scope = TestHosts.ServicesOf(owner).CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OmtsDbContext>();
        var cooperative = await db.Cooperatives.FirstAsync();
        var zone = new FarmingZone { CooperativeId = cooperative.Id, Code = NewCode(), Name = "Zone of the harvest" };
        var raft = new Raft { Zone = zone, Code = NewCode() };
        db.AddRange(zone, raft);
        await AddStaffedHarvestAsync(db, ownerId, requestId, zone, raft, 1, scope.ServiceProvider.GetRequiredService<TimeProvider>().Today());
        await db.SaveChangesAsync();
    }

    private static async Task AddStaffedHarvestAsync(OmtsDbContext db, Guid ownerId, Guid requestId, FarmingZone zone, Raft raft, int cages, DateOnly day)
    {
        if (await db.Set<WorkDayPlan>().AnyAsync(p => p.PurchaseRequestId == requestId && p.JobTypeId == null && p.Status != WorkDayPlanStatus.Cancelled))
        {
            return;
        }

        db.Add(new WorkDayPlan
        {
            Code = "KNL" + NewCode()[..8], Kind = WorkDayPlanKind.Harvest, Status = WorkDayPlanStatus.Ready, WorkDate = day, Zone = zone, Raft = raft,
            PurchaseRequestId = requestId, CreatorAccountId = ownerId, ResponsibleAccountId = ownerId, RequiredPeople = 1, ExpectedEndAt = null, Note = $"{cages} cages", ClientOperationId = Guid.NewGuid(),
        });
    }

    private static string NewCode() => Guid.NewGuid().ToString("N")[..12];

    public static Task<HttpResponseMessage> DeclineAsync(this HttpClient owner, JsonElement request, string? note = "Not enough oysters this week") =>
        owner.PostAsJsonAsync($"/api/purchase-requests/{request.Id()}/decline", new { note, rowVersion = request.RowVersion() });

    public static Task<HttpResponseMessage> CancelAsync(this HttpClient trader, JsonElement request, string? reason = null) =>
        trader.PostAsJsonAsync($"{Mine}/{request.Id()}/cancel", new { reason, rowVersion = request.RowVersion() });

    /// <summary>The request as its trader reads it now, with its current row version.</summary>
    public static async Task<JsonElement> MineAsync(this HttpClient trader, Guid requestId) =>
        await (await trader.GetAsync($"{Mine}/{requestId}")).ReadAsync(HttpStatusCode.OK);

    /// <summary>The request as the Owner or a Zone Manager reads it now.</summary>
    public static async Task<JsonElement> ViewedByStaffAsync(this HttpClient staff, Guid requestId) =>
        await (await staff.GetAsync($"/api/purchase-requests/{requestId}")).ReadAsync(HttpStatusCode.OK);

    public static T GetFromJson<T>(this JsonElement element) => element.Deserialize<T>()!;

    /// <summary>The fields a 400 MSG-GEN-01 points out.</summary>
    public static async Task<List<string>> InvalidFieldsAsync(this HttpResponseMessage response)
    {
        var body = await response.ProblemAsync(HttpStatusCode.BadRequest, "MSG-GEN-01");
        return body.TryGetProperty("fields", out var fields)
            ? fields.EnumerateArray().Select(f => f.GetString()!).ToList()
            : [body.GetProperty("field").GetString()!];
    }

    public static Task<HttpResponseMessage> PostAsJsonRawAsync(this HttpClient client, string path, string json) =>
        client.PostAsync(path, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

    public static Task<HttpResponseMessage> PutAsJsonAsyncRaw(this HttpClient client, string path, string json) =>
        client.PutAsync(path, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

    public static async Task<T> DbAsync<T>(this WebApplicationFactory<Program> api, Func<OmtsDbContext, Task<T>> query)
    {
        using var scope = api.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<OmtsDbContext>());
    }

    /// <summary>Every Notification row of a request, list rows and sendings.</summary>
    public static Task<List<Notification>> NotificationRowsAsync(this WebApplicationFactory<Program> api, Guid requestId) =>
        api.DbAsync(db => db.Notifications.AsNoTracking().Where(n => n.RelatedRecordId == requestId).OrderBy(n => n.CreatedAt).ToListAsync());

    public static Task<List<AuditEvent>> AuditRowsAsync(this WebApplicationFactory<Program> api, Guid requestId) =>
        api.DbAsync(db => db.AuditEvents.AsNoTracking().Where(e => e.RecordType == nameof(PurchaseRequest) && e.RecordId == requestId).ToListAsync());

    /// <summary>Makes the fake SMS sender refuse this number, as the service would (<c>Sms:Fake:FailFor</c>).</summary>
    public static void RefuseSmsTo(this WebApplicationFactory<Program> api, string phoneNumber) =>
        api.Services.GetRequiredService<IOptions<SmsOptions>>().Value.Fake.FailFor.Add(phoneNumber);

    public static void RefusePushTo(this WebApplicationFactory<Program> api, Guid accountId) =>
        api.Services.GetRequiredService<IOptions<PushOptions>>().Value.Fake.FailFor.Add(accountId.ToString());

    public static List<Notification> InList(this IEnumerable<Notification> rows) => rows.Where(n => n.Channel == NotificationChannel.InApp).ToList();

    public static List<Notification> Sendings(this IEnumerable<Notification> rows) => rows.Where(n => n.Channel != NotificationChannel.InApp).ToList();

    public static IEnumerable<Notification> OfType(this IEnumerable<Notification> rows, string type) => rows.Where(n => n.Type == type);
}

/// <summary>The host with the two seams a test sets: the trader message sender, and the hook SALE-05 will fill.</summary>
public sealed class PurchaseRequestStubsFactory : AuthApiFactory
{
    public StubTraderMessageSender Sender { get; } = new();

    public StubFulfilment Fulfilment { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ITraderMessageSender>(Sender);
            services.AddSingleton<IPurchaseRequestFulfilment>(Fulfilment);
        });
    }
}

public sealed class StubTraderMessageSender : ITraderMessageSender
{
    public Func<CancellationToken, Task<DeliveryResult>> Send { get; set; } = _ => Task.FromResult(DeliveryResult.Sent("stub"));

    public NotificationChannel Channel => NotificationChannel.Sms;

    public Task<DeliveryResult> SendAsync(string phoneNumber, string text, CancellationToken cancellationToken = default) => Send(cancellationToken);
}

public sealed class StubFulfilment : IPurchaseRequestFulfilment
{
    public HashSet<Guid> Fulfilled { get; } = [];

    /// <summary>Runs once inside the next check: after the cancel read the row and before it saves, so that the race has one outcome.</summary>
    public Func<Task>? DuringNextCheck { get; set; }

    public async Task<IReadOnlySet<Guid>> FulfilledAmongAsync(IReadOnlyCollection<Guid> requestIds, CancellationToken cancellationToken)
    {
        if (DuringNextCheck is { } action)
        {
            DuringNextCheck = null;
            await action();
        }

        return Fulfilled.Intersect(requestIds).ToHashSet();
    }
}
