using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public partial class SendTestEventTests(SqlServerFixture sql)
{
    private static readonly DateTime Now = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebhookEndpoint Endpoint(string name, bool paused = false, DateTime? archivedAt = null) => new()
    {
        Name = name, Token = "tok-" + Guid.NewGuid().ToString("N"), TargetUrl = "https://target.test/" + name,
        IsPaused = paused, CreatedAt = Now.AddDays(-1), ArchivedAt = archivedAt
    };

    private static async Task SeedAsync(TestDatabase db, params object[] entities)
    {
        await using var ctx = db.NewContext();
        ctx.AddRange(entities);
        await ctx.SaveChangesAsync(Ct);
    }

    private static HttpClient NoRedirectClient(HookRelayWebFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [GeneratedRegex(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""")]
    private static partial Regex TokenPattern();

    private static async Task<string> TokenFromAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url, Ct);
        var match = TokenPattern().Match(html);
        Assert.True(match.Success, $"No antiforgery token found in {url}");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    private static Task<HttpResponseMessage> PostBodyAsync(HttpClient client, Guid endpointId, string token, string body) =>
        client.PostAsync($"/endpoints/{endpointId}/test", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token), new("Template", "custom"), new("Body", body)
        ]), Ct);

    private static async Task<int> EventCountAsync(TestDatabase db)
    {
        await using var ctx = db.NewContext();
        return await ctx.Events.CountAsync(Ct);
    }

    [Fact]
    public async Task Form_prefills_the_chosen_template()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("Shop Payments");
        await SeedAsync(db, ep);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/endpoints/{ep.Id}/test?template=refund.created", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Send test event", html);
        Assert.Contains("Shop Payments", html);
        Assert.Contains("refund.created", html);
        Assert.Contains("refunded_at", html);
        Assert.Matches(TokenPattern(), html);
        Assert.DoesNotMatch(new Regex(@"<script(?![^>]*\bsrc=)[^>]*>"), html);
    }

    [Fact]
    public async Task Endpoint_list_links_to_the_form_for_active_endpoints_only()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var active = Endpoint("active");
        var archived = Endpoint("archived", archivedAt: Now);
        await SeedAsync(db, active, archived);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync("/endpoints?archived=1", Ct);

        Assert.Contains($"/endpoints/{active.Id}/test", html);
        Assert.DoesNotContain($"/endpoints/{archived.Id}/test", html);
    }

    [Fact]
    public async Task Posting_valid_json_stores_a_test_event_and_redirects_to_it()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        await SeedAsync(db, ep);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, $"/endpoints/{ep.Id}/test");

        var response = await PostBodyAsync(client, ep.Id, token, """{"hello":"world"}""");

        await using var ctx = db.NewContext();
        var stored = await ctx.Events.SingleAsync(Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/events/{stored.Id}", response.Headers.Location?.ToString());
        Assert.True(stored.IsTest);
        Assert.Equal(EventStatus.Pending, stored.Status);
        Assert.Equal(Encoding.UTF8.GetBytes("""{"hello":"world"}"""), stored.Body);
    }

    [Fact]
    public async Task Invalid_json_reshows_form_escaped_and_stores_nothing()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        await SeedAsync(db, ep);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, $"/endpoints/{ep.Id}/test");

        var response = await PostBodyAsync(client, ep.Id, token, "<script>alert(1)</script>");
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Body must be valid JSON.", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>alert(1)", html);
        Assert.Equal(0, await EventCountAsync(db));
    }

    [Fact]
    public async Task Body_over_limit_is_rejected()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        await SeedAsync(db, ep);
        await using var factory = new HookRelayWebFactory(db, settings: new Dictionary<string, string?>
        {
            ["Ingest:MaxBodyBytes"] = "64"
        });
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, $"/endpoints/{ep.Id}/test");
        var body = "{\"pad\":\"" + new string('x', 100) + "\"}";

        var response = await PostBodyAsync(client, ep.Id, token, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Body is larger than 64 bytes.", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, await EventCountAsync(db));
    }

    [Fact]
    public async Task Archived_endpoint_gets_404_and_stores_nothing()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var active = Endpoint("active");
        var archived = Endpoint("archived", archivedAt: Now);
        await SeedAsync(db, active, archived);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, $"/endpoints/{active.Id}/test");

        var response = await PostBodyAsync(client, archived.Id, token, "{}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await EventCountAsync(db));
    }

    [Fact]
    public async Task Archived_endpoint_form_redirects_to_the_list()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var archived = Endpoint("archived", archivedAt: Now);
        await SeedAsync(db, archived);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);

        var response = await client.GetAsync($"/endpoints/{archived.Id}/test", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/endpoints", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Paused_endpoint_form_shows_notice()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a", paused: true);
        await SeedAsync(db, ep);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync($"/endpoints/{ep.Id}/test", Ct);

        Assert.Contains("This endpoint is paused", html);
    }

    [Fact]
    public async Task Events_list_and_detail_show_test_badge_only_for_test_events()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        WebhookEvent Event(bool isTest) => new()
        {
            Endpoint = ep, ReceivedAt = Now, Method = "POST", Path = "", QueryString = "", Headers = [],
            Body = "{}"u8.ToArray(), ContentType = "application/json", Status = EventStatus.Pending,
            NextAttemptAt = Now, NextTrigger = AttemptTrigger.Automatic, IsTest = isTest
        };
        var test = Event(isTest: true);
        var real = Event(isTest: false);
        await SeedAsync(db, test, real);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var list = await client.GetStringAsync("/events", Ct);
        var testDetail = await client.GetStringAsync($"/events/{test.Id}", Ct);
        var realDetail = await client.GetStringAsync($"/events/{real.Id}", Ct);

        Assert.Single(Regex.Matches(list, ">TEST<"));
        Assert.Contains(">TEST<", testDetail);
        Assert.DoesNotContain(">TEST<", realDetail);
    }
}
