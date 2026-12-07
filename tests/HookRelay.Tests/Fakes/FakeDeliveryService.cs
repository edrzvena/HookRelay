using System.Collections.Concurrent;
using System.Diagnostics;
using HookRelay.Core.Dtos;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Services;

namespace HookRelay.Tests.Fakes;

public sealed record ClaimCall(string LeaseId, long Timestamp);

public sealed record ProcessCall(Guid EventId, string LeaseId, bool CancelledOnReturn);

public sealed record ReleaseCall(Guid EventId, string LeaseId, TimeSpan Delay, bool Cancellable);

/// <summary>Scriptable <see cref="IDeliveryService"/> that records which lease id every call used.</summary>
public sealed class FakeDeliveryService : IDeliveryService
{
    private readonly ConcurrentQueue<ClaimCall> _claims = new();
    private readonly ConcurrentQueue<Guid> _started = new();
    private readonly ConcurrentQueue<ProcessCall> _processed = new();
    private readonly ConcurrentQueue<ReleaseCall> _released = new();

    public IReadOnlyList<ClaimCall> Claims => [.. _claims];
    public IReadOnlyList<Guid> Started => [.. _started];
    public IReadOnlyList<ProcessCall> Processed => [.. _processed];
    public IReadOnlyList<ReleaseCall> Released => [.. _released];

    /// <summary>Answers claim number n (1-based); defaults to an empty batch.</summary>
    public Func<int, IReadOnlyList<ClaimedEvent>> OnClaim { get; set; } = _ => [];

    /// <summary>Runs inside <see cref="ProcessAsync"/>; defaults to a successful delivery.</summary>
    public Func<ClaimedEvent, CancellationToken, Task<DeliveryAttemptSummary>> OnProcess { get; set; } =
        (evt, _) => Task.FromResult(Delivered(evt));

    public static DeliveryAttemptSummary Delivered(ClaimedEvent evt, bool leaseLost = false) =>
        new(evt.Id, evt.AttemptCount + 1, AttemptOutcome.Success, 200, EventStatus.Delivered, null, leaseLost);

    public static ClaimedEvent Event() =>
        new(Guid.NewGuid(), Guid.NewGuid(), "https://target.test", "POST", "", "", [], [], null, 0, 0, AttemptTrigger.Automatic);

    public Task<IReadOnlyList<ClaimedEvent>> ClaimDueAsync(string workerId, CancellationToken ct)
    {
        _claims.Enqueue(new ClaimCall(workerId, Stopwatch.GetTimestamp()));
        return Task.FromResult(OnClaim(_claims.Count));
    }

    public async Task<DeliveryAttemptSummary> ProcessAsync(ClaimedEvent evt, string workerId, CancellationToken ct)
    {
        _started.Enqueue(evt.Id);
        var summary = await OnProcess(evt, ct);
        _processed.Enqueue(new ProcessCall(evt.Id, workerId, ct.IsCancellationRequested));
        return summary;
    }

    public Task ReleaseAsync(Guid eventId, string workerId, TimeSpan delay, CancellationToken ct)
    {
        _released.Enqueue(new ReleaseCall(eventId, workerId, delay, ct.CanBeCanceled));
        return Task.CompletedTask;
    }
}
