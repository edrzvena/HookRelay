using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Services;
using HookRelay.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Unit.Services;

public class EndpointServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeEndpointRepository _endpoints = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly EndpointService _sut;

    public EndpointServiceTests() =>
        _sut = new EndpointService(_endpoints, _uow, new FakeTokenGenerator("abc"), new FakeTimeProvider(new DateTimeOffset(Now)));

    private WebhookEndpoint Existing()
    {
        var ep = new WebhookEndpoint { Id = Guid.NewGuid(), Name = "old", Token = "t", TargetUrl = "https://old.test", CreatedAt = Now };
        _endpoints.Add(ep);
        return ep;
    }

    [Fact]
    public async Task Create_trims_assigns_token_and_saves_once()
    {
        var dto = await _sut.CreateAsync(new SaveEndpointRequest("  Shop  ", " https://shop.test/hook "), Ct);

        var stored = Assert.Single(_endpoints.Items);
        Assert.Equal("Shop", stored.Name);
        Assert.Equal("abc", stored.Token);
        Assert.Equal("https://shop.test/hook", stored.TargetUrl);
        Assert.Equal(Now, stored.CreatedAt);
        Assert.False(stored.IsPaused);
        Assert.Equal(1, _uow.SaveCount);
        Assert.Equal(new EndpointDto(stored.Id, "Shop", "abc", "https://shop.test/hook", false, Now, null), dto);
    }

    [Theory]
    [InlineData("", "https://t.test")]
    [InlineData("   ", "https://t.test")]
    [InlineData("n", "")]
    [InlineData("n", "not a url")]
    [InlineData("n", "/relative/path")]
    [InlineData("n", "ftp://t.test/x")]
    [InlineData("n", "file:///etc/passwd")]
    [InlineData("n", "javascript:alert(1)")]
    [InlineData("n", "https://user:pw@t.test/x")]
    [InlineData("n", "https://user@t.test/x")]
    [InlineData("n", "http://")]
    public async Task Create_and_update_reject_invalid_input(string name, string url)
    {
        var ep = Existing();
        var request = new SaveEndpointRequest(name, url);

        await Assert.ThrowsAsync<BusinessException>(() => _sut.CreateAsync(request, Ct));
        await Assert.ThrowsAsync<BusinessException>(() => _sut.UpdateAsync(ep.Id, request, Ct));
        Assert.Single(_endpoints.Items);
        Assert.Equal("old", ep.Name);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task Rejects_name_over_100_chars_but_accepts_exactly_100()
    {
        await Assert.ThrowsAsync<BusinessException>(() =>
            _sut.CreateAsync(new SaveEndpointRequest(new string('a', 101), "https://t.test"), Ct));
        await _sut.CreateAsync(new SaveEndpointRequest(new string('a', 100), "https://t.test"), Ct);
    }

    [Fact]
    public async Task Rejects_url_over_2048_chars_but_accepts_exactly_2048()
    {
        var prefix = "https://t.test/";
        var ok = prefix + new string('a', 2048 - prefix.Length);
        await _sut.CreateAsync(new SaveEndpointRequest("n", ok), Ct);
        await Assert.ThrowsAsync<BusinessException>(() => _sut.CreateAsync(new SaveEndpointRequest("n", ok + "a"), Ct));
    }

    [Fact]
    public async Task Update_changes_name_and_url()
    {
        var ep = Existing();

        await _sut.UpdateAsync(ep.Id, new SaveEndpointRequest(" New ", "http://new.test:8080/x?k=v"), Ct);

        Assert.Equal("New", ep.Name);
        Assert.Equal("http://new.test:8080/x?k=v", ep.TargetUrl);
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task Unknown_id_throws_not_found()
    {
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetAsync(id, Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.SetPausedAsync(id, true, Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.ArchiveAsync(id, Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.UpdateAsync(id, new SaveEndpointRequest("n", "https://t.test"), Ct));
    }

    [Fact]
    public async Task SetPaused_toggles_flag()
    {
        var ep = Existing();
        await _sut.SetPausedAsync(ep.Id, true, Ct);
        Assert.True(ep.IsPaused);
        await _sut.SetPausedAsync(ep.Id, false, Ct);
        Assert.False(ep.IsPaused);
    }

    [Fact]
    public async Task Archive_is_blocked_while_events_are_in_flight()
    {
        var ep = Existing();
        _endpoints.EndpointsWithNonFinalEvents.Add(ep.Id);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _sut.ArchiveAsync(ep.Id, Ct));

        Assert.Equal("Endpoint still has events in flight.", ex.Message);
        Assert.Null(ep.ArchivedAt);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task Archive_stamps_time_when_nothing_is_in_flight()
    {
        var ep = Existing();
        await _sut.ArchiveAsync(ep.Id, Ct);
        Assert.Equal(Now, ep.ArchivedAt);
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task List_returns_each_endpoint_with_its_counts()
    {
        var ep = Existing();
        var list = await _sut.ListAsync(Ct);
        var item = Assert.Single(list);
        Assert.Equal(ep.Id, item.Endpoint.Id);
        Assert.All(item.Counts.Values, c => Assert.Equal(0, c));
    }

    private WebhookEndpoint Archived()
    {
        var ep = Existing();
        ep.ArchivedAt = Now;
        return ep;
    }

    [Fact]
    public async Task Archived_endpoint_cannot_be_updated()
    {
        var ep = Archived();

        var ex = await Assert.ThrowsAsync<BusinessException>(
            () => _sut.UpdateAsync(ep.Id, new SaveEndpointRequest("new", "https://new.test"), Ct));

        Assert.Equal("Endpoint is archived.", ex.Message);
        Assert.Equal("old", ep.Name);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Archived_endpoint_cannot_be_paused_or_resumed(bool paused)
    {
        var ep = Archived();
        ep.IsPaused = !paused;

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _sut.SetPausedAsync(ep.Id, paused, Ct));

        Assert.Equal("Endpoint is archived.", ex.Message);
        Assert.Equal(!paused, ep.IsPaused);
        Assert.Equal(0, _uow.SaveCount);
    }
}
