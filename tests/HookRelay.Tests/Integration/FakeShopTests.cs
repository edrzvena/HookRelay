using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HookRelay.FakeShop;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HookRelay.Tests.Integration;

public sealed class FakeShopTests
{
    private const string Payment = """{"type":"payment.succeeded","data":{"order_id":"ord_1","amount":4200}}""";

    private static WebApplicationFactory<FakeShopMarker> CreateFactory(Func<double>? random = null) =>
        new WebApplicationFactory<FakeShopMarker>().WithWebHostBuilder(b =>
        {
            b.UseSetting("FakeShop:SlowDelaySeconds", "0.2");
            b.UseSetting("FakeShop:RetryAfterSeconds", "10");
            if (random is not null)
            {
                b.ConfigureTestServices(s => s.AddSingleton(random));
            }
        });

    private static async Task<HttpResponseMessage> PostPaymentAsync(HttpClient client, string body = Payment, string? eventId = "evt-1")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/payments")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (eventId is not null)
        {
            request.Headers.Add("X-HookRelay-Event-Id", eventId);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task SetModeAsync(HttpClient client, string mode) =>
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/mode/{mode}", null, TestContext.Current.CancellationToken)).StatusCode);

    [Theory]
    [InlineData("Healthy", HttpStatusCode.OK)]
    [InlineData("Down", HttpStatusCode.ServiceUnavailable)]
    [InlineData("Reject", HttpStatusCode.BadRequest)]
    [InlineData("RateLimited", HttpStatusCode.TooManyRequests)]
    [InlineData("slow", HttpStatusCode.OK)]
    public async Task Each_mode_returns_its_status(string mode, HttpStatusCode expected)
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await SetModeAsync(client, mode);

        using var response = await PostPaymentAsync(client);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Rate_limited_sets_retry_after()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await SetModeAsync(client, "RateLimited");

        using var response = await PostPaymentAsync(client);

        Assert.Equal("10", Assert.Single(response.Headers.GetValues("Retry-After")));
    }

    [Fact]
    public async Task Slow_mode_delays_before_responding()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();
        await SetModeAsync(client, "Slow");

        var started = System.Diagnostics.Stopwatch.StartNew();
        using var response = await PostPaymentAsync(client);

        Assert.True(started.Elapsed >= TimeSpan.FromMilliseconds(150), $"elapsed {started.Elapsed}");
    }

    [Fact]
    public async Task Flaky_mode_fails_below_half_and_succeeds_otherwise()
    {
        var next = 0.1;
        await using var factory = CreateFactory(() => next);
        using var client = factory.CreateClient();
        await SetModeAsync(client, "Flaky");

        using var failing = await PostPaymentAsync(client, eventId: "evt-a");
        next = 0.9;
        using var ok = await PostPaymentAsync(client, eventId: "evt-b");

        Assert.Equal(HttpStatusCode.InternalServerError, failing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task Duplicate_event_id_is_counted_once_and_increments_duplicates_ignored()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var first = await PostPaymentAsync(client);
        using var second = await PostPaymentAsync(client);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var state = await client.GetFromJsonAsync<JsonElement>("/api/state", TestContext.Current.CancellationToken);
        var order = Assert.Single(state.GetProperty("orders").EnumerateArray());
        Assert.Equal("evt-1", order.GetProperty("eventId").GetString());
        Assert.Equal("payment.succeeded", order.GetProperty("type").GetString());
        Assert.Equal("ord_1", order.GetProperty("orderId").GetString());
        Assert.Equal("4200", order.GetProperty("amount").GetString());
        Assert.Equal(1, state.GetProperty("duplicatesIgnored").GetInt32());
    }

    [Fact]
    public async Task Mode_switch_is_reflected_in_state_and_unknown_mode_is_rejected()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        await SetModeAsync(client, "down");
        var state = await client.GetFromJsonAsync<JsonElement>("/api/state", TestContext.Current.CancellationToken);
        using var bad = await client.PostAsync("/api/mode/Bogus", null, TestContext.Current.CancellationToken);

        Assert.Equal("Down", state.GetProperty("mode").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Unexpected_body_is_accepted_and_recorded_with_unknown_fields()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await PostPaymentAsync(client, body: "not json at all", eventId: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await client.GetFromJsonAsync<JsonElement>("/api/state", TestContext.Current.CancellationToken);
        var order = Assert.Single(state.GetProperty("orders").EnumerateArray());
        Assert.Equal("unknown", order.GetProperty("type").GetString());
        Assert.Equal("unknown", order.GetProperty("orderId").GetString());
    }

    [Fact]
    public async Task Control_page_is_served_without_inline_script()
    {
        await using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/", TestContext.Current.CancellationToken);

        Assert.Contains("fakeshop.js", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("onclick", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/fakeshop.js", TestContext.Current.CancellationToken)).StatusCode);
    }
}
