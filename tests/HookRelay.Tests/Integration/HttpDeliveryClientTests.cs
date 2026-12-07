using System.Net;
using System.Net.Sockets;
using System.Text;
using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Infrastructure.Options;
using HookRelay.Infrastructure.Providers;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.Extensions.Options;

namespace HookRelay.Tests.Integration;

public class HttpDeliveryClientTests : IClassFixture<StubReceiver>
{
    private readonly StubReceiver _stub;

    public HttpDeliveryClientTests(StubReceiver stub)
    {
        _stub = stub;
        _stub.Reset();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpDeliveryClient NewClient(double timeoutSeconds = 5, int maxBody = 8192)
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        };
        return new HttpDeliveryClient(
            http, Options.Create(new DeliveryOptions { TimeoutSeconds = timeoutSeconds, MaxResponseBodyBytes = maxBody }),
            TimeProvider.System);
    }

    private OutboundRequest Request(
        string method = "POST", string pathAndQuery = "/hook", byte[]? body = null, string? contentType = null,
        params HeaderEntry[] headers) =>
        new(method, new Uri(_stub.BaseAddress, pathAndQuery), headers, body ?? [], contentType);

    [Fact]
    public async Task Sends_method_body_and_headers_byte_exact()
    {
        byte[] body = [0x1f, 0x8b, 0x00, 0xff, 0xfe, 0x80];
        var request = Request("PUT", "/orders/1?a=1&k=v", body, "application/octet-stream",
            new HeaderEntry("X-Tag", "one"), new HeaderEntry("X-Tag", "two"), new HeaderEntry("X-Custom", "v"));

        var result = await NewClient().SendAsync(request, Ct);

        Assert.Equal(AttemptOutcome.Success, result.Outcome);
        Assert.Equal(200, result.StatusCode);
        var received = Assert.Single(_stub.Received);
        Assert.Equal("PUT", received.Method);
        Assert.Equal("/orders/1?a=1&k=v", received.PathAndQuery);
        Assert.Equal(body, received.Body);
        Assert.Equal("application/octet-stream", Assert.Single(received.HeaderValues("Content-Type")));
        Assert.Equal(["one", "two"], received.HeaderValues("X-Tag").SelectMany(v => v.Split(',')).Select(v => v.Trim()));
        Assert.Equal("v", Assert.Single(received.HeaderValues("X-Custom")));
    }

    [Fact]
    public async Task Empty_body_without_content_type_sends_nothing_for_get()
    {
        await NewClient().SendAsync(Request("GET"), Ct);

        var received = Assert.Single(_stub.Received);
        Assert.Empty(received.Body);
        Assert.Empty(received.HeaderValues("Content-Type"));
    }

    [Fact]
    public async Task Does_not_follow_redirects()
    {
        _stub.Respond = (_, ctx) =>
        {
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers.Location = "/elsewhere";
            return Task.CompletedTask;
        };

        var result = await NewClient().SendAsync(Request(), Ct);

        Assert.Equal(AttemptOutcome.HttpError, result.Outcome);
        Assert.Equal(302, result.StatusCode);
        Assert.Single(_stub.Received);
        Assert.Contains(result.ResponseHeaders, h => h.Name == "Location" && h.Value == "/elsewhere");
    }

    [Fact]
    public async Task Times_out()
    {
        _stub.Respond = async (_, ctx) =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(3), ctx.RequestAborted); }
            catch (OperationCanceledException) { }
        };

        var result = await NewClient(timeoutSeconds: 1).SendAsync(Request(), Ct);

        Assert.Equal(AttemptOutcome.Timeout, result.Outcome);
        Assert.Null(result.StatusCode);
        Assert.Equal("Timeout after 1s", result.ErrorMessage);
        Assert.InRange(result.Duration, TimeSpan.FromMilliseconds(800), TimeSpan.FromSeconds(2.5));
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        _stub.Respond = async (_, ctx) =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(3), ctx.RequestAborted); }
            catch (OperationCanceledException) { }
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewClient().SendAsync(Request(), cts.Token));
    }

    [Fact]
    public async Task Connection_refused_is_network_error()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();   // nothing listens on this port any more

        var request = new OutboundRequest("POST", new Uri($"http://127.0.0.1:{port}/x"), [], [1], null);
        var result = await NewClient().SendAsync(request, Ct);

        Assert.Equal(AttemptOutcome.NetworkError, result.Outcome);
        Assert.Null(result.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Theory]
    [InlineData("BAD METHOD", "/hook", "FormatException: ")]          // HttpMethod rejects the token
    [InlineData("POST", "ftp://127.0.0.1/hook", "NotSupportedException: ")]  // handler rejects the scheme
    public async Task Request_the_client_cannot_build_or_send_is_a_network_error_not_an_exception(
        string method, string url, string expectedPrefix)
    {
        var request = new OutboundRequest(method, new Uri(_stub.BaseAddress, url), [], [1], null);

        var result = await NewClient().SendAsync(request, Ct);

        Assert.Equal(AttemptOutcome.NetworkError, result.Outcome);
        Assert.Null(result.StatusCode);
        Assert.StartsWith(expectedPrefix, result.ErrorMessage);
        Assert.Empty(_stub.Received);
    }

    [Fact]
    public async Task Response_body_truncated_at_limit_and_non_utf8_safe()
    {
        _stub.Respond = async (_, ctx) => await ctx.Response.Body.WriteAsync(Encoding.ASCII.GetBytes(new string('a', 20_000)));

        var big = await NewClient().SendAsync(Request(), Ct);

        Assert.Equal(8192, big.ResponseBody!.Length);
        Assert.True(big.ResponseBodyTruncated);

        _stub.Respond = async (_, ctx) => await ctx.Response.Body.WriteAsync(new byte[] { 0xff, 0xfe, 0x41, 0x80 });

        var binary = await NewClient().SendAsync(Request(), Ct);

        Assert.Equal(AttemptOutcome.Success, binary.Outcome);
        Assert.False(binary.ResponseBodyTruncated);
        Assert.Equal("��A�", binary.ResponseBody);
    }

    [Fact]
    public async Task Body_exactly_at_limit_is_not_truncated()
    {
        _stub.Respond = async (_, ctx) => await ctx.Response.Body.WriteAsync(Encoding.ASCII.GetBytes(new string('a', 100)));

        var result = await NewClient(maxBody: 100).SendAsync(Request(), Ct);

        Assert.Equal(100, result.ResponseBody!.Length);
        Assert.False(result.ResponseBodyTruncated);
    }

    [Fact]
    public async Task Parses_retry_after()
    {
        _stub.Respond = (_, ctx) =>
        {
            ctx.Response.StatusCode = 429;
            ctx.Response.Headers.RetryAfter = "7";
            return Task.CompletedTask;
        };

        var result = await NewClient().SendAsync(Request(), Ct);

        Assert.Equal(AttemptOutcome.HttpError, result.Outcome);
        Assert.Equal(429, result.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), result.RetryAfter);
    }
}
