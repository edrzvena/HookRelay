using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;

namespace HookRelay.Core.Interfaces.Repositories;

public interface IEventRepository
{
    void Add(WebhookEvent evt);

    /// <summary>
    /// Atomically claims up to <paramref name="batchSize"/> due Pending/Retrying events of active endpoints
    /// (earliest NextAttemptAt first) for <paramref name="workerId"/> until <paramref name="leaseUntilUtc"/>.
    /// Rows locked by other workers are skipped, so concurrent callers never receive the same event.
    /// </summary>
    Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(
        string workerId, int batchSize, DateTime nowUtc, DateTime leaseUntilUtc, CancellationToken ct);

    /// <summary>
    /// Always records <paramref name="attempt"/>; applies <paramref name="update"/> (and clears the lease) only if the
    /// event is still Delivering and leased by <paramref name="workerId"/>. Both happen in one transaction.
    /// Returns whether the event row was updated.
    /// </summary>
    Task<bool> CompleteAttemptAsync(DeliveryAttempt attempt, EventOutcomeUpdate update, string workerId, CancellationToken ct);

    /// <summary>
    /// Returns an event this worker still owns to Retrying, due at <paramref name="nextAttemptAtUtc"/>, without
    /// recording an attempt.
    /// </summary>
    Task ReleaseClaimAsync(Guid eventId, string workerId, DateTime nextAttemptAtUtc, CancellationToken ct);

    /// <summary>The tracked event, so a change saved through <see cref="IUnitOfWork"/> is guarded by its row version.</summary>
    Task<WebhookEvent?> GetByIdAsync(Guid id, CancellationToken ct);

    /// <summary>Read-only page, newest first.</summary>
    Task<PagedResult<EventListItemDto>> GetPageAsync(EventFilter filter, CancellationToken ct);

    /// <summary>Read-only detail with attempts (newest attempt first), or null.</summary>
    Task<EventDetailDto?> GetDetailAsync(Guid id, CancellationToken ct);

    /// <summary>Counts per status overall, plus the figures for events received at or after <paramref name="sinceUtc"/>.</summary>
    Task<DashboardStatsDto> GetStatsAsync(DateTime sinceUtc, CancellationToken ct);

    /// <summary>
    /// Replays every Failed event of the endpoint in one statement (same reset as a single replay, lease cleared).
    /// Rows in any other status, Delivering included, are never touched. Returns the number requeued.
    /// </summary>
    Task<int> RequeueFailedAsync(Guid endpointId, DateTime nowUtc, CancellationToken ct);

    /// <summary>
    /// Returns Delivering events whose lease expired before <paramref name="nowUtc"/> to Retrying, due now, lock cleared.
    /// Events with a live lease are never touched. Returns the number recovered.
    /// </summary>
    Task<int> RecoverExpiredLeasesAsync(DateTime nowUtc, CancellationToken ct);

    /// <summary>
    /// Deletes Delivered events delivered before <paramref name="cutoffUtc"/>; their attempts cascade.
    /// Events in any other status are never deleted. Returns the number deleted.
    /// </summary>
    Task<int> DeleteDeliveredOlderThanAsync(DateTime cutoffUtc, CancellationToken ct);
}
