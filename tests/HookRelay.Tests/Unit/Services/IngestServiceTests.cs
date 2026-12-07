using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Services;
using HookRelay.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Unit.Services;

public class IngestServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);

    private readonly FakeEndpointRepository _endpoints = new();
    private readonly FakeEventRepository _events = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly IngestService _sut;

    public IngestServiceTests()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(Now));
        _sut = new IngestService(_endpoints, _events, _uow, clock);
    }

    private WebhookEndpoint AddEndpoint(bool paused = false, bool archived = false)
    {
        var ep = new WebhookEndpoint
        {
            Id = Guid.NewGuid(), Name = "e", Token = "tok", TargetUrl = "https://t",
            IsPaused = paused, CreatedAt = Now, ArchivedAt = archived ? Now : null
        };
        _endpoints.Add(ep);
        return ep;
    }

    private static IncomingWebhook Request(string token = "tok") => new(
        token, "POST", "/orders/1", "a=1", [new HeaderEntry("X-Tag", "one"), new HeaderEntry("X-Tag", "two")],
        [1, 2, 3], "application/json", "10.0.0.1");

    [Fact]
    public async Task Stores_event_as_pending_due_now_and_saves_once()
    {
        var ep = AddEndpoint();

        var id = await _sut.IngestAsync(Request(), TestContext.Current.CancellationToken);

        var evt = Assert.Single(_events.Items);
        Assert.Equal(id, evt.Id);
        Assert.Equal(ep.Id, evt.EndpointId);
        Assert.Equal(EventStatus.Pending, evt.Status);
        Assert.Equal(Now, evt.NextAttemptAt);
        Assert.Equal(Now, evt.ReceivedAt);
        Assert.Equal(0, evt.AttemptCount);
        Assert.Equal(AttemptTrigger.Automatic, evt.NextTrigger);
        Assert.Equal("POST", evt.Method);
        Assert.Equal("/orders/1", evt.Path);
        Assert.Equal("a=1", evt.QueryString);
        Assert.Equal([new HeaderEntry("X-Tag", "one"), new HeaderEntry("X-Tag", "two")], evt.Headers);
        Assert.Equal(new byte[] { 1, 2, 3 }, evt.Body);
        Assert.Equal("application/json", evt.ContentType);
        Assert.Equal("10.0.0.1", evt.SourceIp);
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task Unknown_token_throws_NotFound()
    {
        AddEndpoint();

        await Assert.ThrowsAsync<NotFoundException>(
            () => _sut.IngestAsync(Request("nope"), TestContext.Current.CancellationToken));

        Assert.Empty(_events.Items);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task Archived_endpoint_throws_NotFound()
    {
        AddEndpoint(archived: true);

        await Assert.ThrowsAsync<NotFoundException>(
            () => _sut.IngestAsync(Request(), TestContext.Current.CancellationToken));

        Assert.Empty(_events.Items);
    }

    [Fact]
    public async Task Paused_endpoint_still_stores()
    {
        AddEndpoint(paused: true);

        await _sut.IngestAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Single(_events.Items);
        Assert.Equal(1, _uow.SaveCount);
    }

    private static readonly byte[] Json = """{"hello":"world"}"""u8.ToArray();

    [Fact]
    public async Task Send_test_stores_a_pending_json_test_event()
    {
        var ep = AddEndpoint();

        var id = await _sut.SendTestAsync(ep.Id, Json, TestContext.Current.CancellationToken);

        var evt = Assert.Single(_events.Items);
        Assert.Equal(id, evt.Id);
        Assert.True(evt.IsTest);
        Assert.Equal(ep.Id, evt.EndpointId);
        Assert.Equal("POST", evt.Method);
        Assert.Equal("", evt.Path);
        Assert.Equal("", evt.QueryString);
        Assert.Equal("application/json", evt.ContentType);
        Assert.Equal([new HeaderEntry("Content-Type", "application/json"), new HeaderEntry("User-Agent", "HookRelay-Test")],
            evt.Headers);
        Assert.Equal(Json, evt.Body);
        Assert.Null(evt.SourceIp);
        Assert.Equal(EventStatus.Pending, evt.Status);
        Assert.Equal(Now, evt.ReceivedAt);
        Assert.Equal(Now, evt.NextAttemptAt);
        Assert.Equal(AttemptTrigger.Automatic, evt.NextTrigger);
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task Send_test_on_paused_endpoint_is_stored()
    {
        var ep = AddEndpoint(paused: true);

        await _sut.SendTestAsync(ep.Id, Json, TestContext.Current.CancellationToken);

        Assert.Equal(EventStatus.Pending, Assert.Single(_events.Items).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Send_test_on_unknown_or_archived_endpoint_throws_not_found(bool archived)
    {
        var ep = AddEndpoint(archived: archived);
        var id = archived ? ep.Id : Guid.NewGuid();

        await Assert.ThrowsAsync<NotFoundException>(
            () => _sut.SendTestAsync(id, Json, TestContext.Current.CancellationToken));

        Assert.Empty(_events.Items);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("<script>alert(1)</script>")]
    public async Task Send_test_rejects_invalid_json(string body)
    {
        var ep = AddEndpoint();

        var ex = await Assert.ThrowsAsync<BusinessException>(
            () => _sut.SendTestAsync(ep.Id, System.Text.Encoding.UTF8.GetBytes(body), TestContext.Current.CancellationToken));

        Assert.Equal("Body must be valid JSON.", ex.Message);
        Assert.Empty(_events.Items);
    }

    [Fact]
    public async Task Real_ingest_is_never_a_test_event()
    {
        AddEndpoint();
        var spoofed = Request() with { Headers = [new HeaderEntry("X-HookRelay-Test", "true")] };

        await _sut.IngestAsync(spoofed, TestContext.Current.CancellationToken);

        Assert.False(Assert.Single(_events.Items).IsTest);
    }
}
