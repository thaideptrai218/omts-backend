using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OMTS.Api.IntegrationTests.Harvest;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Sales;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using OMTS.Infrastructure.Persistence;
using static OMTS.Api.IntegrationTests.Purchasing.PurchasingTestKit;

namespace OMTS.Api.IntegrationTests.Notifications;

/// <summary>The three ZNS templates of 10/12/2026: the origin of a purchase, notifications to traders and notifications to staff.</summary>
public class NotificationZnsTests(NotificationZnsTests.ZnsApiFactory factory) : IClassFixture<NotificationZnsTests.ZnsApiFactory>
{
    private const string OriginTemplate = "origin-template";
    private const string TraderTemplate = "trader-template";
    private const string StaffTemplate = "staff-template";

    [Fact]
    public async Task The_end_of_a_sale_with_a_qr_code_and_its_resend_tell_the_trader_the_origin()
    {
        var (owner, invoiceId, phone, lotCode) = await SaleAsync();

        var finished = await owner.FinishedAsync(invoiceId, wantsQrCode: true);

        var sent = Assert.Single(factory.Zns.To(phone));
        Assert.Equal((OriginTemplate, lotCode), (sent.TemplateId, sent.Data["lot_code"]));
        Assert.Equal(finished.Text("qrUrl")!.Split('/')[^1], sent.Data["qr_token"]);
        Assert.Equal(
            ["customer_name", "farming_time", "harvest_date", "lot_code", "product_name", "qr_token", "raft_code", "seed_name", "water_status", "zone_name"],
            sent.Data.Keys.Order(StringComparer.Ordinal));
        Assert.All(sent.Data.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
        Assert.NotEqual("Đang cập nhật", sent.Data["farming_time"]);

        // Called again (a retry of the client), the end of the sale sends nothing; a Resend does.
        await owner.FinishedAsync(invoiceId, wantsQrCode: true);
        Assert.Single(factory.Zns.To(phone));
        await (await owner.ResendAsync(invoiceId)).ReadAsync(HttpStatusCode.OK);
        Assert.Equal(2, factory.Zns.To(phone).Select(m => m.TrackingId).Distinct().Count());
    }

    [Fact]
    public async Task A_sale_without_a_qr_code_sends_no_origin()
    {
        var (owner, invoiceId, phone, _) = await SaleAsync();

        await owner.FinishedAsync(invoiceId, wantsQrCode: false);

        Assert.Empty(factory.Zns.To(phone));
    }

    [Fact]
    public async Task A_notification_rings_the_trader_and_the_staff_by_their_own_template_and_not_the_owner()
    {
        var (trader, staff, owner) = (await AccountAsync(SubjectType.Trader), await AccountAsync(SubjectType.Staff), await AccountAsync(SubjectType.CooperativeOwner));
        var cooperative = await factory.EnsureCooperativeAsync();
        var code = AcsTestKit.NewCustomerCode();
        await factory.UseDbAsync(db => db.Customers.Add(new Customer { Code = code, CooperativeId = cooperative.Id, AccountId = trader.Id, Name = "Own" }));

        await NotifyAsync([trader.Id, staff.Id, owner.Id], save: true);

        var toTrader = Assert.Single(factory.Zns.To(trader.PhoneNumber!));
        Assert.Equal((TraderTemplate, code), (toTrader.TemplateId, toTrader.Data["customer_code"]));
        Assert.Equal(StaffTemplate, Assert.Single(factory.Zns.To(staff.PhoneNumber!)).TemplateId);
        Assert.Empty(factory.Zns.To(owner.PhoneNumber!));
    }

    // The notification goes out only once the change it announces is saved, and not when the account turned the type off (ACCOUNT-07).
    [Fact]
    public async Task Nothing_rings_before_the_save_or_for_a_type_the_account_turned_off()
    {
        var staff = await AccountAsync(SubjectType.Staff);
        var off = await AccountAsync(SubjectType.Staff, a => a.NotificationPreferences.Add(new() { Type = NotificationTypes.WorkDayPlanChanged, Push = false }));

        await NotifyAsync([staff.Id, off.Id], save: false);
        Assert.Empty(factory.Zns.To(staff.PhoneNumber!));

        await NotifyAsync([staff.Id, off.Id], save: true);
        Assert.Single(factory.Zns.To(staff.PhoneNumber!));
        Assert.Empty(factory.Zns.To(off.PhoneNumber!));
    }

    /// <summary>A sale of a Published lot to a customer with a phone number, its end not made yet.</summary>
    private async Task<(HttpClient Owner, Guid InvoiceId, string Phone, string LotCode)> SaleAsync()
    {
        var raft = await factory.SeededRaftAsync();
        var owner = raft.Owner.Client;
        var phone = AcsTestKit.NewPhone();
        var customerId = (await owner.CreateCustomerAsync(phone: phone)).Id();
        var productId = (await owner.CreateProductAsync()).Id();
        var unitId = await owner.BaseUnitIdAsync(productId);
        var lanes = await factory.QueryAsync(db => db.SeedingRecordLanes.Select(l => l.Lane).Where(l => l.RaftId == raft.RaftId).Select(l => l.Id).ToListAsync());
        var (now, today) = (DateTimeOffset.UtcNow, Today);

        var lot = new HarvestLot
        {
            LotCode = $"LO{AcsTestKit.NewCode()}", RaftId = raft.RaftId, CycleId = raft.CycleId, HarvestedAt = now, HarvestDate = today, EstimatedKg = 100, WeighedKg = 100,
            RecordedByAccountId = raft.Owner.Account.Id, StatusId = StatusIds.HarvestLot.Open, PublishedAt = now.AddMinutes(-5), Lanes = lanes.Select(l => new HarvestLotLane { LaneId = l }).ToList(),
        };
        var invoice = new SalesInvoice
        {
            Code = $"HD{AcsTestKit.NewCode()}", InvoicedAt = now, InvoiceDate = today, ClaimDeadline = today, ZoneId = raft.ZoneId, CustomerId = customerId, CreatedByAccountId = raft.Owner.Account.Id,
            Subtotal = 300_000, Total = 300_000,
            Lines = [new SalesInvoiceLine { LineNumber = 1, ProductId = productId, HarvestLot = lot, UnitId = unitId, Quantity = 10, Kg = 10, UnitPrice = 30_000, ListPrice = 30_000, Amount = 300_000 }],
        };
        await factory.UseDbAsync(db => db.SalesInvoices.Add(invoice));
        return (owner, invoice.Id, phone, lot.LotCode);
    }

    private Task<Account> AccountAsync(SubjectType type, Action<Account>? configure = null) => factory.AddAccountAsync(AcsTestKit.NewCode(), AcsTestKit.NewPassword(), type, configure);

    private async Task NotifyAsync(Guid[] recipients, bool save)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<INotificationDispatcher>().NotifyAsync(
            recipients, new NotificationContent(NotificationTypes.WorkDayPlanChanged, "Title", UserMessages.MiniAppNotification("Body")), CancellationToken.None);
        if (save)
        {
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
    }

    /// <summary>The test host with the three templates set and a ZNS queue that keeps what it was given.</summary>
    public sealed class ZnsApiFactory : AuthApiFactory
    {
        public RecordingZnsOutbox Zns { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Push:Provider", "Zns");
            builder.UseSetting("Zalo:Zns:OriginTemplateId", OriginTemplate);
            builder.UseSetting("Zalo:Zns:TraderNotificationTemplateId", TraderTemplate);
            builder.UseSetting("Zalo:Zns:StaffNotificationTemplateId", StaffTemplate);
            builder.ConfigureTestServices(services => services.AddSingleton<IZnsOutbox>(Zns));
        }

        // The seeded rows of the model (VAT rates, the status catalog): a sale needs them, and the in-memory database has them only once it is created.
        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = base.CreateHost(builder);
            using var scope = host.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<OmtsDbContext>().Database.EnsureCreated();
            return host;
        }
    }

    public sealed class RecordingZnsOutbox : IZnsOutbox
    {
        private readonly ConcurrentQueue<ZnsMessage> _queued = new();

        public void Enqueue(ZnsMessage message) => _queued.Enqueue(message);

        public List<ZnsMessage> To(string phone) => _queued.Where(m => m.PhoneNumber == "84" + phone[1..]).ToList();
    }
}
