using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Infrastructure.Zalo;

namespace OMTS.Api.IntegrationTests.Auth;

/// <summary>The ZNS adapter (the message that rings an invited employee) against a stubbed business.openapi.zalo.me.</summary>
public class GraphZnsSenderTests
{
    private static readonly ZnsMessage Message = new("84912345678", "123456", new Dictionary<string, string> { ["employee_name"] = "Lan", ["plan_code"] = "KNL000001" }, "work-invitation-1");

    private sealed class FakeTokens(string? current, string? renewed = null) : IZnsAccessTokens
    {
        public int Renewals { get; private set; }
        public int AuthFailures { get; private set; }
        public int Successes { get; private set; }

        public Task<string?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(current);

        public Task<string?> RenewAsync(string? refused, CancellationToken cancellationToken)
        {
            Renewals++;
            return Task.FromResult(renewed);
        }

        public Task ReportSuccessAsync(CancellationToken cancellationToken)
        {
            Successes++;
            return Task.CompletedTask;
        }

        public Task ReportAuthFailureAsync(CancellationToken cancellationToken)
        {
            AuthFailures++;
            return Task.CompletedTask;
        }
    }

    private static GraphZnsSender Sender(Func<HttpRequestMessage, string, HttpResponseMessage> answer, string token = "oa-token", bool testMode = false, FakeTokens? tokens = null)
    {
        var http = new HttpClient(new StubHandler(answer)) { BaseAddress = new Uri("https://business.openapi.zalo.me/") };
        return new GraphZnsSender(http, Options.Create(new ZnsOptions { TestMode = testMode }), tokens ?? new FakeTokens(token.Length == 0 ? null : token), NullLogger<GraphZnsSender>.Instance);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task The_template_and_its_parameters_are_posted_with_the_token_of_the_official_account()
    {
        HttpRequestMessage? sent = null;
        string? body = null;
        var sender = Sender((request, text) =>
        {
            sent = request;
            body = text;
            return Json("""{ "error": 0, "message": "Success", "data": { "msg_id": "abc", "sent_time": "1" } }""");
        });

        var result = await sender.SendAsync(Message);

        Assert.True(result.Succeeded);
        Assert.Equal("abc", result.MessageId);
        Assert.Equal("/message/template", sent!.RequestUri!.AbsolutePath);
        Assert.Equal("oa-token", sent.Headers.GetValues("access_token").Single());
        var json = JsonDocument.Parse(body!).RootElement;
        Assert.Equal(("84912345678", "123456", "work-invitation-1"), (json.GetProperty("phone").GetString(), json.GetProperty("template_id").GetString(), json.GetProperty("tracking_id").GetString()));
        Assert.Equal("Lan", json.GetProperty("template_data").GetProperty("employee_name").GetString());
        Assert.False(json.TryGetProperty("mode", out _));
    }

    [Fact]
    public async Task The_test_mode_sends_the_development_mode_of_zns()
    {
        string? body = null;
        var sender = Sender((_, text) => { body = text; return Json("""{ "error": 0 }"""); }, testMode: true);

        await sender.SendAsync(Message);

        Assert.Equal("development", JsonDocument.Parse(body!).RootElement.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task A_refusal_a_failure_or_a_missing_token_is_a_failed_delivery_and_never_an_exception()
    {
        var refused = await Sender((_, _) => Json("""{ "error": -119, "message": "balance" }""")).SendAsync(Message);
        var down = await Sender((_, _) => throw new HttpRequestException("down")).SendAsync(Message);
        var http = await Sender((_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway)).SendAsync(Message);
        var noToken = await Sender((_, _) => Json("""{ "error": 0 }"""), token: "").SendAsync(Message);

        Assert.Equal(("ZNS_-119", "UNAVAILABLE", "HTTP_502", "NOT_CONFIGURED"), (refused.ErrorCode, down.ErrorCode, http.ErrorCode, noToken.ErrorCode));
        Assert.All(new[] { refused, down, http, noToken }, r => Assert.False(r.Succeeded));
    }

    [Fact]
    public async Task A_refused_token_is_renewed_once_and_the_message_sent_again_and_when_that_fails_the_owners_are_told()
    {
        var used = new List<string>();
        var tokens = new FakeTokens("old", "new");
        var sender = Sender((request, _) =>
        {
            used.Add(request.Headers.GetValues("access_token").Single());
            return Json(used.Count == 1 ? """{ "error": -124 }""" : """{ "error": 0, "data": { "msg_id": "x" } }""");
        }, tokens: tokens);

        var result = await sender.SendAsync(Message);

        Assert.True(result.Succeeded);
        Assert.Equal(["old", "new"], used);
        Assert.Equal((1, 0, 1), (tokens.Renewals, tokens.AuthFailures, tokens.Successes));

        var failing = new FakeTokens("old", "new");
        var refused = await Sender((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized), tokens: failing).SendAsync(Message);

        Assert.Equal("ZNS_AUTH", refused.ErrorCode);
        Assert.Equal((1, 1, 0), (failing.Renewals, failing.AuthFailures, failing.Successes));

        var cannotRenew = new FakeTokens("old");
        await Sender((_, _) => Json("""{ "error": -216 }"""), tokens: cannotRenew).SendAsync(Message);
        Assert.Equal((1, 1), (cannotRenew.Renewals, cannotRenew.AuthFailures));
    }

    [Fact]
    public async Task The_refresh_posts_the_form_with_the_secret_key_header_and_reads_the_new_pair_and_a_refusal_is_rejected_not_unavailable()
    {
        HttpRequestMessage? sent = null;
        string? form = null;
        var ok = new ZaloOaTokenClient(
            new HttpClient(new StubHandler((request, text) => { sent = request; form = text; return Json("""{ "access_token": "a2", "refresh_token": "r2", "expires_in": "90000" }"""); })) { BaseAddress = new Uri("https://oauth.zaloapp.com/") },
            NullLogger<ZaloOaTokenClient>.Instance);

        var result = await ok.RefreshAsync("app-1", "secret-1", "r1", default);

        Assert.Equal(("a2", "r2", 90_000), (result.AccessToken, result.RefreshToken, result.ExpiresInSeconds));
        Assert.Equal("/v4/oa/access_token", sent!.RequestUri!.AbsolutePath);
        Assert.Equal("secret-1", sent.Headers.GetValues("secret_key").Single());
        Assert.Contains("grant_type=refresh_token", form);
        Assert.Contains("refresh_token=r1", form);
        Assert.Contains("app_id=app-1", form);

        var refused = await new ZaloOaTokenClient(new HttpClient(new StubHandler((_, _) => Json("""{ "error": -118, "error_name": "bad" }"""))) { BaseAddress = new Uri("https://oauth.zaloapp.com/") }, NullLogger<ZaloOaTokenClient>.Instance)
            .RefreshAsync("app-1", "secret-1", "r1", default);
        var down = await new ZaloOaTokenClient(new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("down"))) { BaseAddress = new Uri("https://oauth.zaloapp.com/") }, NullLogger<ZaloOaTokenClient>.Instance)
            .RefreshAsync("app-1", "secret-1", "r1", default);

        Assert.Equal((false, true), (refused.Succeeded, refused.Rejected));
        Assert.Equal((false, false), (down.Succeeded, down.Rejected));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
    }
}
