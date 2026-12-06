using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Common.Models;
using OMTS.Domain.Enums;
using OMTS.Infrastructure.Messaging.Fakes;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;

namespace OMTS.Api.IntegrationTests.Accounts;

/// <summary>
/// Owner decision of 06/12/2026: a phone verification code goes through the ZNS OTP template of the Official Account when one is set, and SMS is
/// only the fallback (no template, or Zalo did not take the message).
/// </summary>
public class VerificationCodeZnsTests(VerificationCodeZnsTests.ZnsCodeApiFactory factory) : IClassFixture<VerificationCodeZnsTests.ZnsCodeApiFactory>
{
    private const string TemplateId = "otp-template-1";

    [Fact]
    public async Task A_code_goes_through_the_zns_template_and_no_sms_is_sent()
    {
        var (client, phone) = await OwnerWithUnverifiedPhoneAsync();
        factory.Zns.Fail = false;

        var id = await VerificationIdAsync(await client.PostAsJsonAsync("/api/me/phone-verification", new { }));

        var sent = Assert.Single(factory.Zns.Sent, m => m.PhoneNumber == "84" + phone[1..]);
        Assert.Equal(TemplateId, sent.TemplateId);
        var code = Assert.Single(sent.Data, p => p.Key == "otp").Value;
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Empty(factory.Services.GetRequiredService<FakeSmsSender>().Inbox.List(phone));

        var token = await VerifyAsync(client, id, code);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/me/phone-verification/confirm", new { verificationToken = token })).StatusCode);
    }

    [Fact]
    public async Task When_zalo_does_not_take_the_message_the_code_goes_by_sms()
    {
        var (client, phone) = await OwnerWithUnverifiedPhoneAsync();
        factory.Zns.Fail = true;

        var id = await VerificationIdAsync(await client.PostAsJsonAsync("/api/me/phone-verification", new { }));

        Assert.Contains(factory.Zns.Sent, m => m.PhoneNumber == "84" + phone[1..]);
        var token = await VerifyAsync(client, id, factory.LastSmsCode(phone));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/me/phone-verification/confirm", new { verificationToken = token })).StatusCode);
        Assert.NotNull(await factory.QueryAsync(db => db.Accounts.Where(a => a.PhoneNumber == phone).Select(a => a.PhoneVerifiedAt).SingleAsync()));
    }

    // The Cooperative Owner needs no zone-role pair to log in, so the test needs nothing else.
    private async Task<(HttpClient Client, string Phone)> OwnerWithUnverifiedPhoneAsync()
    {
        var phone = NewPhone();
        var owner = await factory.AddAccountAsync(NewCode(), Password, SubjectType.CooperativeOwner, a => { a.PhoneNumber = phone; a.PhoneVerifiedAt = null; });
        return (await factory.LoginAsync(owner.Username), phone);
    }

    /// <summary>The test host with an OTP template set and a ZNS sender that records what it was asked to send.</summary>
    public sealed class ZnsCodeApiFactory : AuthApiFactory
    {
        public RecordingZnsSender Zns { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Zalo:Zns:VerificationCodeTemplateId", TemplateId);
            builder.ConfigureTestServices(services => services.AddTransient<IZnsSender>(_ => Zns));
        }
    }

    public sealed class RecordingZnsSender : IZnsSender
    {
        public ConcurrentQueue<ZnsMessage> Sent { get; } = new();

        public bool Fail { get; set; }

        public Task<DeliveryResult> SendAsync(ZnsMessage message, CancellationToken cancellationToken = default)
        {
            Sent.Enqueue(message);
            return Task.FromResult(Fail ? DeliveryResult.Failed("TEST_FAILURE") : DeliveryResult.Sent(message.TrackingId));
        }
    }
}
