using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class IngestEndpointTests(SqlServerFixture sql)
{
    private const string Token = "tok123";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task SeedEndpointAsync(TestDatabase db, bool paused = false)
    {
        await using var ctx = db.NewContext();
        ctx.Add(new WebhookEndpoint
        {
            Name = "e", Token = Token, TargetUrl = "https://t.example", IsPaused = paused,
            CreatedAt = new DateTime(2026, 11, 26, 9, 0, 0, DateTimeKind.Utc)
        });
        await ctx.SaveChangesAsync(Ct);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("GET")]
    public async Task Any_method_is_accepted_and_stored(string method)
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), $"/in/{Token}"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var eventId = json.GetProperty("eventId").GetGuid();
        await using var ctx = db.NewContext();
        var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
        Assert.Equal(method, evt.Method);
        Assert.Equal("", evt.Path);
        Assert.Equal(EventStatus.Pending, evt.Status);
    }

    [Fact]
    public async Task Sub_path_query_headers_and_raw_body_are_stored()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();
        var body = Encoding.UTF8.GetBytes("x=1&y=%20");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/in/{Token}/orders/1?a=1&a=2")
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new("application/x-www-form-urlencoded");
        request.Headers.Add("X-Tag", ["one", "two"]);

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var ctx = db.NewContext();
        var evt = await ctx.Events.SingleAsync(Ct);
        Assert.Equal("/orders/1", evt.Path);
        Assert.Equal("a=1&a=2", evt.QueryString);
        Assert.Equal(body, evt.Body);
        Assert.Equal("application/x-www-form-urlencoded", evt.ContentType);
        var tags = evt.Headers.Where(h => h.Name.Equals("X-Tag", StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Value).ToList();
        Assert.Equal(["one", "two"], tags);
    }

    [Fact]
    public async Task Empty_body_without_content_type_is_stored()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/in/{Token}", null, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var ctx = db.NewContext();
        var evt = await ctx.Events.SingleAsync(Ct);
        Assert.Empty(evt.Body);
        Assert.Null(evt.ContentType);
    }

    [Fact]
    public async Task Unknown_token_returns_404_and_stores_nothing()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/in/nope", new StringContent("x"), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var ctx = db.NewContext();
        Assert.Empty(await ctx.Events.ToListAsync(Ct));
    }

    [Fact]
    public async Task Body_over_1MB_returns_413_and_stores_nothing()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/in/{Token}", new ByteArrayContent(new byte[1_048_577]), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        await using var ctx = db.NewContext();
        Assert.Empty(await ctx.Events.ToListAsync(Ct));
    }

    [Fact]
    public async Task Body_of_exactly_1MB_is_accepted()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/in/{Token}", new ByteArrayContent(new byte[1_048_576]), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Storage_failure_returns_503()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db, services =>
        {
            services.RemoveAll<IIngestService>();
            services.AddScoped<IIngestService, ThrowingIngestService>();
        });
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/in/{Token}", new StringContent("x"), Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Theory]
    [InlineData("/in/tok123/a/../b")]
    [InlineData("/in/tok123/a/./b")]
    [InlineData("/in/tok123/a/%2e%2e/b")]
    [InlineData("/in/tok123/a/%252e%252e/b")]
    [InlineData("/in/tok123/%2E/b")]
    public async Task Dot_segments_in_sub_path_return_400_and_store_nothing(string rawPath)
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await SeedEndpointAsync(db);
        await using var factory = new HookRelayWebFactory(db);

        // HttpClient would collapse dot segments itself, so drive the server directly with the decoded path.
        var context = await factory.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = rawPath;
        }, Ct);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        await using var ctx = db.NewContext();
        Assert.Empty(await ctx.Events.ToListAsync(Ct));
    }

    private sealed class ThrowingIngestService : IIngestService
    {
        public Task<Guid> IngestAsync(HookRelay.Core.Dtos.IncomingWebhook request, CancellationToken ct) =>
            throw new InvalidOperationException("storage down");

        public Task<Guid> SendTestAsync(Guid endpointId, byte[] body, CancellationToken ct) =>
            throw new InvalidOperationException("storage down");
    }
}
