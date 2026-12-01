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

    private static GraphZnsSender Sender(Func<HttpRequestMessage, string, HttpResponseMessage> answer, string token = "oa-token", bool testMode = false)
    {
        var http = new HttpClient(new StubHandler(answer)) { BaseAddress = new Uri("https://business.openapi.zalo.me/") };
        return new GraphZnsSender(http, Options.Create(new ZnsOptions { AccessToken = token, TestMode = testMode }), NullLogger<GraphZnsSender>.Instance);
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

    private sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
    }
}
