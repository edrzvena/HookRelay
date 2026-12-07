using System.Net;
using System.Text.RegularExpressions;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public partial class DashboardTests(SqlServerFixture sql)
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebhookEndpoint Endpoint(string name, DateTime? archivedAt = null) => new()
    {
        Name = name, Token = "tok-" + Guid.NewGuid().ToString("N"), TargetUrl = "https://target.test/" + name,
        CreatedAt = Now.AddDays(-1), ArchivedAt = archivedAt
    };

    private static WebhookEvent Event(WebhookEndpoint ep, EventStatus status, string path = "/p") => new()
    {
        Endpoint = ep, ReceivedAt = Now, Method = "POST", Path = path, QueryString = "a=1",
        Headers = [new("X-Tag", "one")], Body = "{}"u8.ToArray(), ContentType = "application/json",
        Status = status, NextAttemptAt = Now, NextTrigger = AttemptTrigger.Automatic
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

    /// <summary>Loads a page (which sets the antiforgery cookie) and returns the form token in it.</summary>
    private static async Task<string> TokenFromAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url, Ct);
        var match = TokenPattern().Match(html);
        Assert.True(match.Success, $"No antiforgery token found in {url}");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    [Fact]
    public async Task Script_in_body_headers_path_and_query_is_escaped_on_detail_page()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("<b>shop</b>");
        var evt = Event(ep, EventStatus.Failed, "/<b>");
        evt.QueryString = "q=<i>";
        evt.Body = "<script>alert(1)</script>"u8.ToArray();
        evt.ContentType = "text/html";
        evt.Headers = [new("X-Evil", "<img src=x onerror=alert(1)>")];
        evt.LastError = "<script>alert(3)</script>";
        evt.Attempts.Add(new DeliveryAttempt
        {
            AttemptNumber = 1, Trigger = AttemptTrigger.Automatic, StartedAt = Now, DurationMs = 5,
            Outcome = AttemptOutcome.HttpError, StatusCode = 500,
            ResponseHeaders = [new("X-Resp", "<img src=y onerror=alert(2)>")],
            ResponseBody = "<script>alert(2)</script>", ErrorMessage = "<script>alert(4)</script>"
        });
        await SeedAsync(db, evt);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var detail = await client.GetStringAsync($"/events/{evt.Id}", Ct);
        var list = await client.GetStringAsync("/events", Ct);
        var endpoints = await client.GetStringAsync("/endpoints", Ct);

        Assert.Contains("&lt;script&gt;", detail);
        foreach (var page in new[] { detail, list, endpoints })
        {
            Assert.DoesNotContain("<script>alert", page);
            Assert.DoesNotContain("<img src=", page);
            Assert.DoesNotContain("<b>", page);
            Assert.DoesNotContain("<i>", page);
        }
        Assert.Contains("&lt;b&gt;", detail);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", detail);
    }

    [Fact]
    public async Task Events_list_filters_by_status()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        await SeedAsync(db, Event(ep, EventStatus.Failed, "/failed-one"), Event(ep, EventStatus.Delivered, "/delivered-one"));
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var failed = await client.GetStringAsync("/events?status=Failed", Ct);
        var all = await client.GetStringAsync("/events", Ct);

        Assert.Contains("/failed-one", failed);
        Assert.DoesNotContain("/delivered-one", failed);
        Assert.Contains("/failed-one", all);
        Assert.Contains("/delivered-one", all);
    }

    [Fact]
    public async Task Replay_post_requires_antiforgery_token()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var evt = Event(Endpoint("a"), EventStatus.Failed);
        await SeedAsync(db, evt);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);

        var response = await client.PostAsync($"/events/{evt.Id}/replay", new FormUrlEncodedContent([]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var ctx = db.NewContext();
        Assert.Equal(EventStatus.Failed, (await ctx.Events.SingleAsync(Ct)).Status);
    }

    [Fact]
    public async Task Replay_post_with_token_requeues_event()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var evt = Event(Endpoint("a"), EventStatus.Failed);
        await SeedAsync(db, evt);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, $"/events/{evt.Id}");

        var response = await client.PostAsync($"/events/{evt.Id}/replay",
            new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/events/{evt.Id}", response.Headers.Location?.ToString());
        await using var ctx = db.NewContext();
        var stored = await ctx.Events.SingleAsync(Ct);
        Assert.Equal(EventStatus.Pending, stored.Status);
        Assert.Equal(AttemptTrigger.Replay, stored.NextTrigger);
    }

    [Fact]
    public async Task Create_endpoint_with_invalid_url_shows_validation_error()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, "/endpoints/create");

        var response = await client.PostAsync("/endpoints/create", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token), new("Name", "Shop"), new("TargetUrl", "ftp://nope")
        ]), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Target URL must be an absolute http or https URL", await response.Content.ReadAsStringAsync(Ct));
        await using var ctx = db.NewContext();
        Assert.Empty(await ctx.Endpoints.ToListAsync(Ct));
    }

    [Fact]
    public async Task Create_endpoint_with_valid_input_redirects_to_the_list_showing_the_ingest_url_of_the_request()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, "/endpoints/create");

        var response = await client.PostAsync("/endpoints/create", new FormUrlEncodedContent(
        [
            new("__RequestVerificationToken", token), new("Name", "Shop"), new("TargetUrl", "https://shop.test/hook")
        ]), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await using var ctx = db.NewContext();
        var stored = await ctx.Endpoints.SingleAsync(Ct);
        var list = await client.GetStringAsync("/endpoints", Ct);
        Assert.Contains($"http://localhost/in/{stored.Token}", list);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/endpoints")]
    [InlineData("/events")]
    public async Task Security_headers_present_on_dashboard_pages(string url)
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(url, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'",
            Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task Hangfire_dashboard_is_exempt_from_the_csp()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db, settings: new Dictionary<string, string?>
        {
            ["Hangfire:Dashboard:AllowAnonymous"] = "true"
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/hangfire", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Pages_contain_no_inline_script_or_style()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        var evt = Event(ep, EventStatus.Retrying);
        await SeedAsync(db, evt);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        foreach (var url in new[] { "/", "/endpoints", "/endpoints/create", "/events", $"/events/{evt.Id}" })
        {
            var html = await client.GetStringAsync(url, Ct);
            Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
            Assert.DoesNotContain("<style", html);
            Assert.DoesNotMatch(@"\sstyle\s*=", html);
            Assert.DoesNotMatch(@"\son\w+\s*=", html);
        }
    }

    [Fact]
    public async Task Partial_returns_only_list_markup()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var evt = Event(Endpoint("a"), EventStatus.Retrying, "/partial-row");
        await SeedAsync(db, evt);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var full = await client.GetStringAsync("/events", Ct);
        var partial = await client.GetStringAsync("/events?partial=1", Ct);
        var detailPartial = await client.GetStringAsync($"/events/{evt.Id}?partial=1", Ct);

        Assert.Contains("<html", full);
        Assert.DoesNotContain("<html", partial);
        Assert.Contains("/partial-row", partial);
        Assert.Contains("data-next-attempt=\"2026-11-26T10:00:00.000Z\"", partial);
        Assert.DoesNotContain("<html", detailPartial);
        Assert.Contains("Retrying", detailPartial);
        Assert.Contains("data-next-attempt=\"2026-11-26T10:00:00.000Z\"", detailPartial);
    }

    [Fact]
    public async Task Detail_fragment_omits_the_request_body_headers_and_polling_stops_for_terminal_status()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        var retrying = Event(ep, EventStatus.Retrying);
        var delivered = Event(ep, EventStatus.Delivered);
        var failed = Event(ep, EventStatus.Failed);
        foreach (var e in new[] { retrying, delivered, failed })
        {
            e.Body = "BODY-MARKER-12345"u8.ToArray();
            e.ContentType = "text/plain";
            e.Headers = [new("X-Marker", "HEADER-MARKER")];
        }
        await SeedAsync(db, retrying, delivered, failed);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var page = await client.GetStringAsync($"/events/{retrying.Id}", Ct);
        var live = await client.GetStringAsync($"/events/{retrying.Id}?partial=1", Ct);
        var deliveredLive = await client.GetStringAsync($"/events/{delivered.Id}?partial=1", Ct);
        var failedLive = await client.GetStringAsync($"/events/{failed.Id}?partial=1", Ct);

        Assert.Contains("BODY-MARKER-12345", page);
        Assert.DoesNotContain("BODY-MARKER-12345", live);
        Assert.DoesNotContain("HEADER-MARKER", live);
        Assert.Contains("data-live-terminal=\"false\"", live);
        Assert.Contains("data-live-terminal=\"true\"", deliveredLive);
        Assert.Contains("data-live-terminal=\"true\"", failedLive);
        Assert.Contains("data-live-terminal=\"true\"", await client.GetStringAsync($"/events/{delivered.Id}", Ct));
    }

    [Fact]
    public async Task Body_over_64_kb_is_cut_with_a_note()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var evt = Event(Endpoint("a"), EventStatus.Delivered);
        evt.Body = new string('a', 70_000).Select(c => (byte)c).ToArray();
        evt.ContentType = "text/plain";
        await SeedAsync(db, evt);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var page = await client.GetStringAsync($"/events/{evt.Id}", Ct);

        Assert.Contains("Showing first 64 KB of 70000 bytes", page);
        Assert.Contains(new string('a', 65_536), page);
        Assert.DoesNotContain(new string('a', 65_537), page);
    }

    [Fact]
    public async Task List_poll_runs_no_endpoint_query_and_the_full_page_only_the_names_query()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        var evt = Event(ep, EventStatus.Delivered);
        await SeedAsync(db, evt);
        var calls = new List<string>();
        await using var factory = new HookRelayWebFactory(db, services =>
        {
            services.AddScoped<HookRelay.Core.Services.EndpointService>();
            services.AddScoped<HookRelay.Core.Interfaces.Services.IEndpointService>(sp =>
                new SpyEndpointService(sp.GetRequiredService<HookRelay.Core.Services.EndpointService>(), calls));
        });
        using var client = factory.CreateClient();

        await client.GetStringAsync("/events?partial=1", Ct);
        Assert.Empty(calls);

        var full = await client.GetStringAsync("/events", Ct);
        Assert.Equal(["ListNamesAsync"], calls);
        Assert.Contains("<option value=\"" + ep.Id + "\"", full);

        calls.Clear();
        await client.GetStringAsync($"/events/{evt.Id}", Ct);
        await client.GetStringAsync($"/events/{evt.Id}?partial=1", Ct);
        Assert.Empty(calls);
    }

    private sealed class SpyEndpointService(
        HookRelay.Core.Services.EndpointService inner, List<string> calls) : HookRelay.Core.Interfaces.Services.IEndpointService
    {
        private T Log<T>(T value, string name) { calls.Add(name); return value; }

        public Task<IReadOnlyList<HookRelay.Core.Dtos.EndpointSummaryDto>> ListAsync(CancellationToken ct) =>
            Log(inner.ListAsync(ct), nameof(ListAsync));
        public Task<IReadOnlyList<HookRelay.Core.Dtos.EndpointNameDto>> ListNamesAsync(CancellationToken ct) =>
            Log(inner.ListNamesAsync(ct), nameof(ListNamesAsync));
        public Task<HookRelay.Core.Dtos.EndpointDto> GetAsync(Guid id, CancellationToken ct) =>
            Log(inner.GetAsync(id, ct), nameof(GetAsync));
        public Task<HookRelay.Core.Dtos.EndpointDto> CreateAsync(HookRelay.Core.Dtos.SaveEndpointRequest request, CancellationToken ct) =>
            Log(inner.CreateAsync(request, ct), nameof(CreateAsync));
        public Task UpdateAsync(Guid id, HookRelay.Core.Dtos.SaveEndpointRequest request, CancellationToken ct) =>
            Log(inner.UpdateAsync(id, request, ct), nameof(UpdateAsync));
        public Task SetPausedAsync(Guid id, bool paused, CancellationToken ct) =>
            Log(inner.SetPausedAsync(id, paused, ct), nameof(SetPausedAsync));
        public Task ArchiveAsync(Guid id, CancellationToken ct) => Log(inner.ArchiveAsync(id, ct), nameof(ArchiveAsync));
    }

    [Fact]
    public async Task Archived_endpoints_are_hidden_by_default_and_read_only_when_shown()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var live = Endpoint("live-ep");
        var old = Endpoint("old-ep", Now);
        var oldEvent = Event(old, EventStatus.Failed, "/old-event");
        await SeedAsync(db, live, oldEvent);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var byDefault = await client.GetStringAsync("/endpoints", Ct);
        var shown = await client.GetStringAsync("/endpoints?archived=1", Ct);
        var detail = await client.GetStringAsync($"/events/{oldEvent.Id}", Ct);

        Assert.Contains("live-ep", byDefault);
        Assert.DoesNotContain("old-ep", byDefault);
        Assert.Contains("old-ep", shown);
        Assert.Contains("Archived", shown);
        Assert.DoesNotContain($"/endpoints/{old.Id}/pause", shown);
        Assert.DoesNotContain($"/endpoints/{old.Id}/edit", shown);
        Assert.Contains("Archived", detail);
        Assert.DoesNotContain("/replay", detail);
    }

    [Fact]
    public async Task Unknown_event_is_a_404_page()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/events/{Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("<html", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Business_error_on_post_redirects_back_with_the_message()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        await SeedAsync(db, ep, Event(ep, EventStatus.Pending));
        await using var factory = new HookRelayWebFactory(db);
        using var client = NoRedirectClient(factory);
        var token = await TokenFromAsync(client, "/endpoints");

        var response = await client.PostAsync($"/endpoints/{ep.Id}/archive",
            new FormUrlEncodedContent([new("__RequestVerificationToken", token)]), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = await client.GetStringAsync("/endpoints", Ct);
        Assert.Contains("Endpoint still has events in flight.", page);
    }

    [Fact]
    public async Task Health_endpoint_reports_healthy_with_database()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(Ct));
    }
}
