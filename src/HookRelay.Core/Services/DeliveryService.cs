using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Providers;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Core.Policies;

namespace HookRelay.Core.Services;

public class DeliveryService(
    IEventRepository events,
    IDeliveryClient client,
    BackoffCalculator backoff,
    DeliverySettings settings,
    TimeProvider clock) : IDeliveryService
{
    /// <summary>Length of the nvarchar(2000) error columns.</summary>
    public const int MaxErrorLength = 2000;

    public Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(string workerId, CancellationToken ct)
    {
        var now = Now();
        return events.ClaimDueAsync(workerId, settings.BatchSize, now, now + settings.Lease, ct);
    }

    public async Task<DeliveryAttemptSummary> ProcessAsync(ClaimedEvent evt, string workerId, CancellationToken ct)
    {
        var attemptNumber = evt.AttemptCount + 1;
        var cycle = evt.CycleAttemptCount + 1;
        var startedAt = Now();

        var result = await client.SendAsync(ForwardRequestFactory.Create(evt, attemptNumber), ct);

        var now = Now();
        var decision = OutcomeClassifier.Classify(result.Outcome, result.StatusCode);
        var detail = result.ErrorMessage ?? (result.StatusCode is { } code ? $"HTTP {code}" : result.Outcome.ToString());

        EventStatus status;
        DateTime nextAttemptAt = now;
        DateTime? deliveredAt = null;
        DateTime? scheduled = null;
        string? lastError = null;

        switch (decision)
        {
            case DeliveryDecision.Success:
                status = EventStatus.Delivered;
                deliveredAt = now;
                break;
            case DeliveryDecision.Retry when cycle < settings.Retry.MaxAttemptsPerCycle:
                status = EventStatus.Retrying;
                // Always through BackoffCalculator: a hostile Retry-After can be huge and it applies the cap.
                nextAttemptAt = now + backoff.NextDelay(cycle, result.RetryAfter);
                scheduled = nextAttemptAt;
                lastError = detail;
                break;
            case DeliveryDecision.Retry:
                status = EventStatus.Failed;
                lastError = $"{detail} (gave up after {cycle} attempts)";
                break;
            default:
                status = EventStatus.Failed;
                lastError = $"{detail} (not retried)";
                break;
        }

        lastError = Cap(lastError);
        var attempt = new DeliveryAttempt
        {
            EventId = evt.Id,
            AttemptNumber = attemptNumber,
            Trigger = evt.NextTrigger,
            StartedAt = startedAt,
            DurationMs = (int)Math.Min(int.MaxValue, result.Duration.TotalMilliseconds),
            Outcome = result.Outcome,
            StatusCode = result.StatusCode,
            ResponseHeaders = [.. result.ResponseHeaders],
            ResponseBody = result.ResponseBody,
            ResponseBodyTruncated = result.ResponseBodyTruncated,
            ErrorMessage = result.Outcome == AttemptOutcome.Success ? null : Cap(detail),
            ScheduledNextAttemptAt = scheduled
        };
        var update = new EventOutcomeUpdate(status, attemptNumber, cycle, nextAttemptAt, deliveredAt, lastError);

        // A produced result must be recorded even when shutdown was requested meanwhile.
        var leaseOwned = await events.CompleteAttemptAsync(attempt, update, workerId, CancellationToken.None);

        return new DeliveryAttemptSummary(
            evt.Id, attemptNumber, result.Outcome, result.StatusCode, status,
            scheduled, !leaseOwned);
    }

    public Task ReleaseAsync(Guid eventId, string workerId, TimeSpan delay, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        return events.ReleaseClaimAsync(eventId, workerId, Now() + delay, ct);
    }

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;

    private static string? Cap(string? text) =>
        text is { Length: > MaxErrorLength } ? text[..MaxErrorLength] : text;
}
