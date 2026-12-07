using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Services;
using HookRelay.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Unit.Services;

public class EventServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeEndpointRepository _endpoints = new();
    private readonly FakeEventRepository _events = new();
    private readonly FakeUnitOfWork _uow = new();
    private readonly EventService _sut;

    public EventServiceTests() =>
        _sut = new EventService(_events, _endpoints, _uow, new FakeTimeProvider(new DateTimeOffset(Now)));

    private WebhookEndpoint AddEndpoint(bool archived = false)
    {
        var ep = new WebhookEndpoint { Id = Guid.NewGuid(), ArchivedAt = archived ? Now : null };
        _endpoints.Add(ep);
        return ep;
    }

    private WebhookEvent AddEvent(EventStatus status, WebhookEndpoint? endpoint = null)
    {
        var evt = new WebhookEvent
        {
            Id = Guid.NewGuid(), EndpointId = (endpoint ?? AddEndpoint()).Id, Status = status, AttemptCount = 5, CycleAttemptCount = 3,
            NextAttemptAt = Now.AddHours(1), NextTrigger = AttemptTrigger.Automatic,
            DeliveredAt = Now.AddDays(-1), LastError = "boom", LockedBy = "w1", LockedUntil = Now.AddMinutes(1)
        };
        _events.Add(evt);
        return evt;
    }

    [Theory]
    [InlineData(EventStatus.Failed)]
    [InlineData(EventStatus.Delivered)]
    [InlineData(EventStatus.Retrying)]
    [InlineData(EventStatus.Pending)]
    public async Task Replay_resets_the_cycle_and_saves_once(EventStatus from)
    {
        var evt = AddEvent(from);

        await _sut.ReplayAsync(evt.Id, Ct);

        Assert.Equal(EventStatus.Pending, evt.Status);
        Assert.Equal(0, evt.CycleAttemptCount);
        Assert.Equal(Now, evt.NextAttemptAt);
        Assert.Equal(AttemptTrigger.Replay, evt.NextTrigger);
        Assert.Null(evt.DeliveredAt);
        Assert.Null(evt.LastError);
        Assert.Null(evt.LockedBy);
        Assert.Null(evt.LockedUntil);
        Assert.Equal(5, evt.AttemptCount);   // lifetime counter is kept
        Assert.Equal(1, _uow.SaveCount);
    }

    [Fact]
    public async Task Replay_of_a_delivering_event_is_refused_untouched()
    {
        var evt = AddEvent(EventStatus.Delivering);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _sut.ReplayAsync(evt.Id, Ct));

        Assert.Equal("Event is being delivered right now; try again in a moment.", ex.Message);
        Assert.Equal(EventStatus.Delivering, evt.Status);
        Assert.Equal("w1", evt.LockedBy);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task Replay_unknown_event_throws_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.ReplayAsync(Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.GetDetailAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task ReplayFailed_requeues_through_the_repository_and_returns_the_count()
    {
        var ep = new WebhookEndpoint { Id = Guid.NewGuid() };
        _endpoints.Add(ep);
        _events.RequeueResult = 4;

        var count = await _sut.ReplayFailedAsync(ep.Id, Ct);

        Assert.Equal(4, count);
        Assert.Equal([(ep.Id, Now)], _events.Requeued);
    }

    [Fact]
    public async Task ReplayFailed_for_unknown_endpoint_throws_not_found()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _sut.ReplayFailedAsync(Guid.NewGuid(), Ct));
        Assert.Empty(_events.Requeued);
    }

    [Fact]
    public async Task Replay_of_an_event_of_an_archived_endpoint_is_refused_untouched()
    {
        var evt = AddEvent(EventStatus.Failed, AddEndpoint(archived: true));

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _sut.ReplayAsync(evt.Id, Ct));

        Assert.Equal("Endpoint is archived.", ex.Message);
        Assert.Equal(EventStatus.Failed, evt.Status);
        Assert.Equal(0, _uow.SaveCount);
    }

    [Fact]
    public async Task ReplayFailed_for_an_archived_endpoint_is_refused()
    {
        var ep = AddEndpoint(archived: true);

        var ex = await Assert.ThrowsAsync<BusinessException>(() => _sut.ReplayFailedAsync(ep.Id, Ct));

        Assert.Equal("Endpoint is archived.", ex.Message);
        Assert.Empty(_events.Requeued);
    }
}
