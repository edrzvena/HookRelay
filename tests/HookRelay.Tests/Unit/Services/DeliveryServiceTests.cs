using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Policies;
using HookRelay.Core.Services;
using HookRelay.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Unit.Services;

public class DeliveryServiceTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private static readonly RetrySettings Retry = new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30), 3);
    private static readonly DeliverySettings Settings = new(Retry, 5, TimeSpan.FromSeconds(60));

    private readonly FakeEventRepository _events = new();
    private readonly FakeDeliveryClient _client = new();
    private readonly DeliveryService _sut;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public DeliveryServiceTests()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(Now));
        _sut = new DeliveryService(_events, _client, new BackoffCalculator(Retry, new FixedRandomSource(0.5)), Settings, clock);
    }

    private static ClaimedEvent Claimed(int attempts = 0, int cycle = 0, AttemptTrigger trigger = AttemptTrigger.Automatic) => new(
        Guid.NewGuid(), Guid.NewGuid(), "https://t.test/x", "POST", "/orders/1", "a=1",
        [new HeaderEntry("X-Tag", "one")], [1, 2, 3], "application/json", attempts, cycle, trigger);

    private void Respond(DeliveryResult result) => _client.Handler = (_, _) => Task.FromResult(result);

    [Fact]
    public async Task Success_marks_delivered_and_records_attempt()
    {
        var evt = Claimed(attempts: 1, cycle: 1);

        var summary = await _sut.ProcessAsync(evt, "w1", Ct);

        Assert.Equal(new DeliveryAttemptSummary(evt.Id, 2, AttemptOutcome.Success, 200, EventStatus.Delivered, null, false), summary);
        var (attempt, update, worker) = Assert.Single(_events.Completed);
        Assert.Equal("w1", worker);
        Assert.Equal(EventStatus.Delivered, update.Status);
        Assert.Equal(Now, update.DeliveredAt);
        Assert.Null(update.LastError);
        Assert.Equal(2, update.AttemptCount);
        Assert.Equal(2, update.CycleAttemptCount);
        Assert.Equal(evt.Id, attempt.EventId);
        Assert.Equal(2, attempt.AttemptNumber);
        Assert.Equal(Now, attempt.StartedAt);
        Assert.Equal(12, attempt.DurationMs);
        Assert.Equal("ok", attempt.ResponseBody);
        Assert.Equal([new HeaderEntry("X-Resp", "1")], attempt.ResponseHeaders);
        Assert.Null(attempt.ErrorMessage);
        Assert.Null(attempt.ScheduledNextAttemptAt);
        var sent = Assert.Single(_client.Requests);
        Assert.Contains(sent.Headers, h => h is { Name: "X-HookRelay-Attempt", Value: "2" });
    }

    [Fact]
    public async Task Retryable_failure_schedules_next_attempt_with_backoff()
    {
        Respond(FakeDeliveryClient.Http(503));

        var summary = await _sut.ProcessAsync(Claimed(), "w1", Ct);

        // base 2s * 2^0 * 0.5 random = 1s
        Assert.Equal(EventStatus.Retrying, summary.NewStatus);
        Assert.Equal(Now.AddSeconds(1), summary.NextAttemptAt);
        var (attempt, update, _) = Assert.Single(_events.Completed);
        Assert.Equal(Now.AddSeconds(1), update.NextAttemptAt);
        Assert.Equal("HTTP 503", update.LastError);
        Assert.Equal("HTTP 503", attempt.ErrorMessage);
        Assert.Equal(Now.AddSeconds(1), attempt.ScheduledNextAttemptAt);
        Assert.Null(update.DeliveredAt);
    }

    [Fact]
    public async Task Retry_after_header_is_honoured()
    {
        Respond(FakeDeliveryClient.Http(429, TimeSpan.FromSeconds(10)));

        var summary = await _sut.ProcessAsync(Claimed(), "w1", Ct);

        Assert.Equal(Now.AddSeconds(10), summary.NextAttemptAt);
    }

    [Fact]
    public async Task Hostile_retry_after_is_capped_and_never_overflows()
    {
        Respond(FakeDeliveryClient.Http(429, TimeSpan.MaxValue));

        var summary = await _sut.ProcessAsync(Claimed(), "w1", Ct);

        Assert.Equal(Now.AddSeconds(30), summary.NextAttemptAt);
    }

    [Fact]
    public async Task Exhausted_cycle_marks_failed()
    {
        Respond(FakeDeliveryClient.Http(503));

        var summary = await _sut.ProcessAsync(Claimed(attempts: 2, cycle: 2), "w1", Ct);

        Assert.Equal(EventStatus.Failed, summary.NewStatus);
        Assert.Null(summary.NextAttemptAt);
        var (attempt, update, _) = Assert.Single(_events.Completed);
        Assert.Equal("HTTP 503 (gave up after 3 attempts)", update.LastError);
        Assert.Null(attempt.ScheduledNextAttemptAt);
    }

    [Fact]
    public async Task Permanent_failure_marks_failed_immediately()
    {
        Respond(FakeDeliveryClient.Http(400));

        var summary = await _sut.ProcessAsync(Claimed(), "w1", Ct);

        Assert.Equal(EventStatus.Failed, summary.NewStatus);
        Assert.Equal("HTTP 400 (not retried)", Assert.Single(_events.Completed).Update.LastError);
    }

    [Fact]
    public async Task Timeout_uses_client_error_text()
    {
        Respond(new DeliveryResult(AttemptOutcome.Timeout, null, [], null, false, null, "Timeout after 10s", TimeSpan.FromSeconds(10)));

        var summary = await _sut.ProcessAsync(Claimed(), "w1", Ct);

        Assert.Equal(EventStatus.Retrying, summary.NewStatus);
        Assert.Equal("Timeout after 10s", Assert.Single(_events.Completed).Update.LastError);
    }

    [Fact]
    public async Task Replay_trigger_is_recorded_on_attempt()
    {
        await _sut.ProcessAsync(Claimed(trigger: AttemptTrigger.Replay), "w1", Ct);

        Assert.Equal(AttemptTrigger.Replay, Assert.Single(_events.Completed).Attempt.Trigger);
    }

    [Fact]
    public async Task Lost_lease_is_reported()
    {
        _events.LeaseOwned = false;

        var summary = await _sut.ProcessAsync(Claimed(), "w1", Ct);

        Assert.True(summary.LeaseLost);
        Assert.Single(_events.Completed);   // the attempt is still recorded
    }

    [Fact]
    public async Task Long_error_text_is_capped_at_2000_characters()
    {
        var huge = new string('x', 5000);
        Respond(new DeliveryResult(AttemptOutcome.NetworkError, null, [], null, false, null, huge, TimeSpan.Zero));

        await _sut.ProcessAsync(Claimed(), "w1", Ct);

        var (attempt, update, _) = Assert.Single(_events.Completed);
        Assert.Equal(2000, update.LastError!.Length);
        Assert.Equal(2000, attempt.ErrorMessage!.Length);
    }

    [Fact]
    public async Task Attempt_is_recorded_with_a_non_cancellable_token_even_when_caller_is_cancelled()
    {
        using var cts = new CancellationTokenSource();
        CancellationToken seen = default;
        _events.OnComplete = ct => seen = ct;
        _client.Handler = (_, _) =>
        {
            cts.Cancel();                       // shutdown requested while the send finishes
            return Task.FromResult(FakeDeliveryClient.Ok());
        };

        await _sut.ProcessAsync(Claimed(), "w1", cts.Token);

        Assert.False(seen.CanBeCanceled);
        Assert.Single(_events.Completed);
    }

    [Fact]
    public async Task Cancellation_from_client_propagates_without_recording()
    {
        _client.Handler = (_, ct) => throw new OperationCanceledException(ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sut.ProcessAsync(Claimed(), "w1", Ct));
        Assert.Empty(_events.Completed);
    }

    [Fact]
    public async Task Claim_uses_batch_size_and_lease()
    {
        _events.Due.AddRange(Enumerable.Range(0, 8).Select(_ => Claimed()));

        var claimed = await _sut.ClaimDueAsync("w1", Ct);

        Assert.Equal(5, claimed.Count);
        Assert.Equal(Now.AddSeconds(60), _events.LastLeaseUntil);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public async Task Release_makes_the_event_due_after_the_delay(int delaySeconds)
    {
        var id = Guid.NewGuid();

        await _sut.ReleaseAsync(id, "w1", TimeSpan.FromSeconds(delaySeconds), Ct);

        Assert.Equal((id, "w1", Now.AddSeconds(delaySeconds)), Assert.Single(_events.Released));
    }

    [Fact]
    public async Task Release_rejects_a_negative_delay()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => _sut.ReleaseAsync(Guid.NewGuid(), "w1", TimeSpan.FromSeconds(-1), Ct));

        Assert.Empty(_events.Released);
    }
}
