using HookRelay.Core.Dtos;
using HookRelay.Core.Interfaces.Services;

namespace HookRelay.Tests.Fakes;

/// <summary>Decorates the real service to count the deliveries one host made.</summary>
public sealed class CountingDeliveryService(IDeliveryService inner, CountingDeliveryService.Counter counter) : IDeliveryService
{
    public sealed class Counter
    {
        private int _processed;
        public int Processed => Volatile.Read(ref _processed);
        public void Increment() => Interlocked.Increment(ref _processed);
    }

    public Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(string workerId, CancellationToken ct) =>
        inner.ClaimDueAsync(workerId, ct);

    public async Task<DeliveryAttemptSummary> ProcessAsync(ClaimedEvent evt, string workerId, CancellationToken ct)
    {
        var summary = await inner.ProcessAsync(evt, workerId, ct);
        counter.Increment();
        return summary;
    }

    public Task ReleaseAsync(Guid eventId, string workerId, TimeSpan delay, CancellationToken ct) =>
        inner.ReleaseAsync(eventId, workerId, delay, ct);
}
