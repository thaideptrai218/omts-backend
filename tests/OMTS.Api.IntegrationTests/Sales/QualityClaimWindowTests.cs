using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Common;
using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Cooperatives.CooperativeProfileQaKit;
using static OMTS.Api.IntegrationTests.Farming.FarmingTestKit;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>The claim window of the customer settings: a trader reports a problem only for so many days after the invoice date.</summary>
public class QualityClaimWindowTests
{
    private sealed record Sold(HttpClient Owner, TraderActor Trader, Guid InvoiceId);

    // The invoice row is written directly: the claim window needs only a completed invoice of the trader, not the harvest and the sale behind it.
    private static async Task<Sold> SoldAsync(AuthApiFactory api)
    {
        var cooperative = await api.EnsureCooperativeAsync();
        var owner = await api.OwnerAsync();
        var trader = await api.TraderAsync(name: "Thuong lai A");
        var zone = new FarmingZone { CooperativeId = cooperative.Id, Code = NewCode(), Name = "Zone" };
        var invoice = new SalesInvoice
        {
            Code = "HD" + NewCode(), ZoneId = zone.Id, CustomerId = trader.Profile.Id, CreatedByAccountId = owner.Account.Id,
            InvoicedAt = TimeProvider.System.GetUtcNow(), InvoiceDate = TimeProvider.System.Today(), ClaimDeadline = TimeProvider.System.Today().AddDays(3), Total = 300_000m,
        };
        await api.UseDbAsync(db =>
        {
            db.FarmingZones.Add(zone);
            db.SalesInvoices.Add(invoice);
        });
        return new Sold(owner.Client, trader, invoice.Id);
    }

    private static Task InvoicedDaysAgoAsync(AuthApiFactory api, Guid invoiceId, int days) =>
        api.UseDbAsync(db => db.SalesInvoices.Where(i => i.Id == invoiceId).ToList().ForEach(i =>
        {
            i.InvoiceDate = TimeProvider.System.Today().AddDays(-days);
            i.ClaimDeadline = i.InvoiceDate.AddDays(3);
        }));

    private static async Task<HttpResponseMessage> SaveWindowAsync(HttpClient owner, int? days)
    {
        var current = await (await owner.GetAsync("/api/customer-settings")).ReadAsync(HttpStatusCode.OK);
        return await owner.PutAsJsonAsync("/api/customer-settings", new
        {
            debtWarningEnabled = false,
            allowMoreDebtOverLimit = true,
            noDebtForWalkIn = true,
            requiredFields = current.GetProperty("requiredFields"),
            rowVersion = current.Text("rowVersion"),
            claimWindowDays = days,
        });
    }

    [Fact]
    public async Task The_last_day_of_the_window_is_open_and_the_next_day_is_refused_with_nothing_stored()
    {
        using var api = new QualityClaimApiFactory();
        var world = await SoldAsync(api);
        await InvoicedDaysAgoAsync(api, world.InvoiceId, 4);

        var refused = await (await world.Trader.Client.PostClaimAsync(world.InvoiceId)).ReadAsync(HttpStatusCode.Conflict);

        Assert.Equal((QualityClaimWindow.ReasonCode, "MSG-GEN-09"), (refused.Text("reasonCode"), refused.Text("code")));
        Assert.Empty(StoredKeys(api, OMTS.Application.Features.Files.FileCategories.QualityClaimPhotos));
        Assert.Equal(0, await api.QueryAsync(db => db.QualityClaims.CountAsync()));

        await InvoicedDaysAgoAsync(api, world.InvoiceId, 3);
        Assert.Equal(HttpStatusCode.Created, (await world.Trader.Client.PostClaimAsync(world.InvoiceId)).StatusCode);
    }

    [Fact]
    public async Task A_new_setting_moves_no_deadline_of_an_invoice_already_saved()
    {
        using var api = new QualityClaimApiFactory();
        var world = await SoldAsync(api);
        await InvoicedDaysAgoAsync(api, world.InvoiceId, 7);

        var saved = await (await SaveWindowAsync(world.Owner, 30)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(30, saved.GetProperty("claimWindowDays").GetInt32());

        var mine = await (await world.Trader.Client.GetAsync($"/api/me/invoices/{world.InvoiceId}")).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(TimeProvider.System.Today().AddDays(-4).ToString("yyyy-MM-dd"), mine.Text("claimDeadline"));
        var refused = await (await world.Trader.Client.PostClaimAsync(world.InvoiceId)).ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(QualityClaimWindow.ReasonCode, refused.Text("reasonCode"));

        // A client that does not send the field keeps what is stored.
        var kept = await (await SaveWindowAsync(world.Owner, null)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(30, kept.GetProperty("claimWindowDays").GetInt32());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task A_window_outside_1_to_365_days_is_refused(int days)
    {
        using var api = new QualityClaimApiFactory();
        var world = await SoldAsync(api);

        var answer = await SaveWindowAsync(world.Owner, days);

        Assert.Contains("Claim window days", await answer.InvalidFieldsAsync());
    }

    [SqlServerFact]
    public async Task The_migration_gives_each_invoice_already_saved_the_days_the_cooperative_has_set()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync();
        var cooperative = new Cooperative { FullName = "HTX", ClaimWindowDays = 5 };
        var account = new Account { Username = "owner", DisplayName = "Owner", SubjectType = SubjectType.CooperativeOwner, StatusId = StatusIds.Account.Active };
        var invoice = new SalesInvoice
        {
            Code = "HD000001", InvoicedAt = DateTimeOffset.UtcNow, InvoiceDate = new DateOnly(2026, 12, 1), Zone = new FarmingZone { Cooperative = cooperative, Code = "KV01", Name = "A" },
            CreatedByAccountId = account.Id,
        };
        db.AddRange(cooperative, account, invoice);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Down takes the deadline away; Up runs again over an invoice that exists.
        await migrator.MigrateAsync("20261208162209_CooperativeClaimWindowDays");
        await migrator.MigrateAsync();

        Assert.Equal(new DateOnly(2026, 12, 6), await db.SalesInvoices.Where(i => i.Id == invoice.Id).Select(i => i.ClaimDeadline).SingleAsync());
    }
}
