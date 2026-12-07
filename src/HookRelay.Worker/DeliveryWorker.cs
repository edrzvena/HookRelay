using HookRelay.Core.Dtos;
using HookRelay.Core.Interfaces.Services;
using Microsoft.Extensions.Options;

namespace HookRelay.Worker;

/// <summary>
/// Claims due events and delivers them with bounded parallelism.
/// <para>
/// Every claim uses its own lease id (<c>{ProcessId}:{batch guid}</c>) for the claim and for completing or releasing
/// the events of that batch, so a late complete/release from an earlier batch can never touch a later claim of the
/// same event by this process.
/// </para>
/// <para>
/// Stopping is two-phase: the stop request ends claiming, releases claimed events that have not started and lets
/// in-flight deliveries finish; when the host's shutdown timeout elapses, in-flight deliveries are cancelled and their
/// events released.
/// </para>
/// </summary>
public sealed class DeliveryWorker(
    IServiceScopeFactory scopes, IOptions<DeliveryWorkerOptions> options, ILogger<DeliveryWorker> logger) : BackgroundService
{
    /// <summary>Pause after a failed claim, for example while the database is down.</summary>
    public static readonly TimeSpan ClaimFailureBackoff = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Delay before an event is due again after an unexpected failure escaped delivery (for example the database failing
    /// while the attempt is recorded), so an event that keeps failing that way cannot hot-loop.
    /// </summary>
    public const int UnexpectedFailureRetryDelaySeconds = 30;

    /// <summary>How long a stop still waits for releases after in-flight deliveries were cancelled.</summary>
    private static readonly TimeSpan ReleaseGrace = TimeSpan.FromSeconds(5);

    /// <summary>Keeps a lease id ("{machine}:{32 hex}:{32 hex}") within the nvarchar(128) LockedBy column.</summary>
    private const int MaxMachineNameLength = 60;

    private readonly DeliveryWorkerOptions _options = options.Value;
    private readonly CancellationTokenSource _abortInFlight = new();

    /// <summary>Identifies this worker process: <c>{MachineName}:{guid}</c>.</summary>
    public string ProcessId { get; } =
        $"{Environment.MachineName[..Math.Min(Environment.MachineName.Length, MaxMachineNameLength)]}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Delivery worker {ProcessId} started (poll interval {PollIntervalMs} ms, max parallelism {MaxParallelism})",
            ProcessId, _options.PollIntervalMs, _options.MaxParallelism);
        var pollInterval = TimeSpan.FromMilliseconds(_options.PollIntervalMs);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = _options.MaxParallelism };

        while (!stoppingToken.IsCancellationRequested)
        {
            var leaseId = $"{ProcessId}:{Guid.NewGuid():N}";
            IReadOnlyList<ClaimedEvent> batch;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                batch = await scope.ServiceProvider.GetRequiredService<IDeliveryService>()
                    .ClaimDueAsync(leaseId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Claiming due events failed; retrying in {RetryDelay}", ClaimFailureBackoff);
                await DelayAsync(ClaimFailureBackoff, stoppingToken);
                continue;
            }

            if (batch.Count == 0)
            {
                await DelayAsync(pollInterval, stoppingToken);
                continue;
            }

            // Not cancelled by the stop request: every claimed event is either delivered or released.
            await Parallel.ForEachAsync(batch, parallel, (evt, _) => new ValueTask(DeliverAsync(evt, leaseId, stoppingToken)));
        }

        logger.LogInformation("Delivery worker {ProcessId} stopped", ProcessId);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation(
            "Delivery worker {ProcessId} stopping: no new claims, waiting for in-flight deliveries", ProcessId);
        // Returns when the loop has finished or when the host's shutdown timeout (cancellationToken) elapses.
        await base.StopAsync(cancellationToken);

        if (ExecuteTask is { IsCompleted: false } running)
        {
            // Timeout elapsed first: cancel in-flight deliveries and let their releases finish.
            await _abortInFlight.CancelAsync();
            try
            {
                await running.WaitAsync(ReleaseGrace, CancellationToken.None);
            }
            catch (TimeoutException)
            {
                logger.LogWarning(
                    "Delivery worker {ProcessId} did not finish releasing within {Grace}; leases will expire instead",
                    ProcessId, ReleaseGrace);
            }
        }
    }

    public override void Dispose()
    {
        _abortInFlight.Dispose();
        base.Dispose();
    }

    private async Task DeliverAsync(ClaimedEvent evt, string leaseId, CancellationToken stoppingToken)
    {
        using var logScope = logger.BeginScope("EventId {EventId}, EndpointId {EndpointId}", evt.Id, evt.EndpointId);
        if (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Event {EventId} was not started before shutdown; releasing it", evt.Id);
            await ReleaseAsync(evt, leaseId, TimeSpan.Zero);
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var summary = await scope.ServiceProvider.GetRequiredService<IDeliveryService>()
                .ProcessAsync(evt, leaseId, _abortInFlight.Token);
            if (summary.LeaseLost)
                logger.LogWarning(
                    "Event {EventId} attempt {AttemptNumber} ({Outcome}, HTTP {StatusCode}) was recorded, but its lease " +
                    "had been taken over; the event state is left to the new owner",
                    summary.EventId, summary.AttemptNumber, summary.Outcome, summary.StatusCode);
            else
                logger.LogInformation(
                    "Event {EventId} attempt {AttemptNumber}: {Outcome}, HTTP {StatusCode} -> {Status}, next attempt at {NextAttemptAt}",
                    summary.EventId, summary.AttemptNumber, summary.Outcome, summary.StatusCode, summary.NewStatus,
                    summary.NextAttemptAt);
        }
        catch (OperationCanceledException) when (_abortInFlight.IsCancellationRequested)
        {
            logger.LogWarning("Delivery of event {EventId} was cancelled by the shutdown timeout; releasing it", evt.Id);
            await ReleaseAsync(evt, leaseId, TimeSpan.Zero);
        }
        catch (Exception ex)
        {
            var retryIn = TimeSpan.FromSeconds(UnexpectedFailureRetryDelaySeconds);
            logger.LogError(ex, "Delivering event {EventId} failed unexpectedly; releasing it, due again in {RetryDelay}",
                evt.Id, retryIn);
            await ReleaseAsync(evt, leaseId, retryIn);
        }
    }

    private async Task ReleaseAsync(ClaimedEvent evt, string leaseId, TimeSpan delay)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IDeliveryService>()
                .ReleaseAsync(evt.Id, leaseId, delay, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Releasing event {EventId} failed; it becomes due again when its lease expires", evt.Id);
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException)
        {
            // Stop requested; the loop condition ends the worker.
        }
    }
}
