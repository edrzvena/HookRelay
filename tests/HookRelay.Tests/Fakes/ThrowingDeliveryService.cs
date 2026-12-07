using HookRelay.Core.Dtos;
using HookRelay.Core.Interfaces.Services;

namespace HookRelay.Tests.Fakes;

/// <summary>Decorates the real service; processing the chosen event throws as if recording it had failed.</summary>
public sealed class ThrowingDeliveryService(IDeliveryService inner, Func<Guid, bool> throwsFor) : IDeliveryService
{
    public Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(string workerId, CancellationToken ct) =>
        inner.ClaimDueAsync(workerId, ct);

    public Task<DeliveryAttemptSummary> ProcessAsync(ClaimedEvent evt, string workerId, CancellationToken ct) =>
        throwsFor(evt.Id)
            ? throw new InvalidOperationException("simulated failure while recording the attempt")
            : inner.ProcessAsync(evt, workerId, ct);

    public Task ReleaseAsync(Guid eventId, string workerId, TimeSpan delay, CancellationToken ct) =>
        inner.ReleaseAsync(eventId, workerId, delay, ct);
}
