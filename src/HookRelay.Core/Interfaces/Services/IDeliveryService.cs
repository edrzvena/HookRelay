using HookRelay.Core.Dtos;

namespace HookRelay.Core.Interfaces.Services;

public interface IDeliveryService
{
    Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(string workerId, CancellationToken ct);

    /// <summary>
    /// Delivers one claimed event and records the attempt. <paramref name="ct"/> only governs the HTTP send; once a
    /// result exists it is recorded even during shutdown. <see cref="OperationCanceledException"/> from the send
    /// propagates so the caller can release the claim.
    /// </summary>
    Task<DeliveryAttemptSummary> ProcessAsync(ClaimedEvent evt, string workerId, CancellationToken ct);

    /// <summary>
    /// Hands a claimed event back without recording an attempt; it becomes due again after <paramref name="delay"/>
    /// (zero for a shutdown, longer after an unexpected failure so a broken event cannot hot-loop).
    /// </summary>
    Task ReleaseAsync(Guid eventId, string workerId, TimeSpan delay, CancellationToken ct);
}
