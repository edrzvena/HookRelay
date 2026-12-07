using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Repositories;

namespace HookRelay.Tests.Fakes;

public sealed class FakeEventRepository : IEventRepository
{
    public List<WebhookEvent> Items { get; } = [];

    /// <summary>Events handed out by <see cref="ClaimDueAsync"/>, front first.</summary>
    public List<ClaimedEvent> Due { get; } = [];

    public List<(DeliveryAttempt Attempt, EventOutcomeUpdate Update, string WorkerId)> Completed { get; } = [];

    public List<(Guid EventId, string WorkerId, DateTime NowUtc)> Released { get; } = [];

    /// <summary>What <see cref="CompleteAttemptAsync"/> returns; false simulates a lease taken over by another worker.</summary>
    public bool LeaseOwned { get; set; } = true;

    public DateTime? LastLeaseUntil { get; private set; }

    /// <summary>Observes the token <see cref="CompleteAttemptAsync"/> was called with.</summary>
    public Action<CancellationToken>? OnComplete { get; set; }

    public void Add(WebhookEvent evt)
    {
        if (evt.Id == Guid.Empty) evt.Id = Guid.NewGuid();   // EF would assign it on save
        Items.Add(evt);
    }

    public Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(
        string workerId, int batchSize, DateTime nowUtc, DateTime leaseUntilUtc, CancellationToken ct)
    {
        LastLeaseUntil = leaseUntilUtc;
        var batch = Due.Take(batchSize).ToList();
        Due.RemoveRange(0, batch.Count);
        return Task.FromResult<IReadOnlyList<ClaimedEvent>>(batch);
    }

    public Task<bool> CompleteAttemptAsync(DeliveryAttempt attempt, EventOutcomeUpdate update, string workerId, CancellationToken ct)
    {
        OnComplete?.Invoke(ct);
        Completed.Add((attempt, update, workerId));
        return Task.FromResult(LeaseOwned);
    }

    public Task ReleaseClaimAsync(Guid eventId, string workerId, DateTime nextAttemptAtUtc, CancellationToken ct)
    {
        Released.Add((eventId, workerId, nextAttemptAtUtc));
        return Task.CompletedTask;
    }

    public Task<WebhookEvent?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(e => e.Id == id));

    public Task<PagedResult<EventListItemDto>> GetPageAsync(EventFilter filter, CancellationToken ct) =>
        throw new NotSupportedException("Query projections are covered by the integration tests.");

    public Task<EventDetailDto?> GetDetailAsync(Guid id, CancellationToken ct) => Task.FromResult<EventDetailDto?>(null);

    public Task<DashboardStatsDto> GetStatsAsync(DateTime sinceUtc, CancellationToken ct) =>
        throw new NotSupportedException("Query projections are covered by the integration tests.");

    public List<(Guid EndpointId, DateTime NowUtc)> Requeued { get; } = [];

    /// <summary>What <see cref="RequeueFailedAsync"/> returns.</summary>
    public int RequeueResult { get; set; }

    public Task<int> RequeueFailedAsync(Guid endpointId, DateTime nowUtc, CancellationToken ct)
    {
        Requeued.Add((endpointId, nowUtc));
        return Task.FromResult(RequeueResult);
    }

    public int RecoverResult { get; set; }
    public int DeleteResult { get; set; }
    public List<DateTime> RecoverCalls { get; } = [];
    public List<DateTime> DeleteCalls { get; } = [];

    public Task<int> RecoverExpiredLeasesAsync(DateTime nowUtc, CancellationToken ct)
    {
        RecoverCalls.Add(nowUtc);
        return Task.FromResult(RecoverResult);
    }

    public Task<int> DeleteDeliveredOlderThanAsync(DateTime cutoffUtc, CancellationToken ct)
    {
        DeleteCalls.Add(cutoffUtc);
        return Task.FromResult(DeleteResult);
    }
}
