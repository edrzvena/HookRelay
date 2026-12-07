using System.Diagnostics;
using System.Text.RegularExpressions;
using HookRelay.Core.Dtos;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Tests.Fakes;
using HookRelay.Tests.Helpers;
using HookRelay.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HookRelay.Tests.Unit.Worker;

public class DeliveryWorkerTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider _services;

        public Harness(FakeDeliveryService fake, int maxParallelism = 4)
        {
            Fake = fake;
            _services = new ServiceCollection().AddSingleton<IDeliveryService>(fake).BuildServiceProvider();
            Worker = new DeliveryWorker(
                _services.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new DeliveryWorkerOptions { PollIntervalMs = 10, MaxParallelism = maxParallelism }),
                Logger);
        }

        public FakeDeliveryService Fake { get; }
        public ListLogger<DeliveryWorker> Logger { get; } = new();
        public DeliveryWorker Worker { get; }

        public IEnumerable<LogEntry> Logged(LogLevel level) => Logger.Entries.Where(e => e.Level == level);

        public async ValueTask DisposeAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));   // never hang a failed test
            await Worker.StopAsync(timeout.Token);
            Worker.Dispose();
            await _services.DisposeAsync();
        }
    }

    [Fact]
    public async Task Every_claim_gets_its_own_lease_id_which_its_batch_is_processed_with()
    {
        ClaimedEvent e1 = FakeDeliveryService.Event(), e2 = FakeDeliveryService.Event();
        var fake = new FakeDeliveryService { OnClaim = n => n switch { 1 => [e1], 2 => [e2], _ => [] } };
        await using var h = new Harness(fake);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => fake.Processed.Count == 2 && fake.Claims.Count >= 3, Deadline, "both batches are processed");
        await h.Worker.StopAsync(Ct);

        var processId = h.Worker.ProcessId;
        Assert.Matches("^.+:[0-9a-f]{32}$", processId);
        Assert.StartsWith(Environment.MachineName[..Math.Min(Environment.MachineName.Length, 60)], processId);
        var leases = fake.Claims.Select(c => c.LeaseId).ToList();
        Assert.All(leases, l => Assert.Matches($"^{Regex.Escape(processId)}:[0-9a-f]{{32}}$", l));
        Assert.All(leases, l => Assert.True(l.Length <= 128, "LockedBy is nvarchar(128)"));
        Assert.Equal(leases.Count, leases.Distinct().Count());
        Assert.Equal(
            [new ProcessCall(e1.Id, leases[0], false), new ProcessCall(e2.Id, leases[1], false)],
            fake.Processed.OrderBy(p => leases.IndexOf(p.LeaseId)));
        Assert.Empty(fake.Released);
        Assert.Contains(h.Logged(LogLevel.Information), e => e.Message.Contains(processId));
    }

    [Fact]
    public async Task Exception_while_processing_is_logged_the_event_released_and_the_loop_continues()
    {
        ClaimedEvent bad = FakeDeliveryService.Event(), good = FakeDeliveryService.Event(), later = FakeDeliveryService.Event();
        var fake = new FakeDeliveryService
        {
            OnClaim = n => n switch { 1 => [bad, good], 2 => [later], _ => [] },
            OnProcess = (evt, _) => evt == bad
                ? throw new InvalidOperationException("boom")
                : Task.FromResult(FakeDeliveryService.Delivered(evt))
        };
        await using var h = new Harness(fake);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => fake.Processed.Any(p => p.EventId == later.Id), Deadline, "the next batch is processed");
        await h.Worker.StopAsync(Ct);

        var firstLease = fake.Claims[0].LeaseId;
        // Due again only after a pause, so an event that keeps failing this way cannot hot-loop.
        Assert.Equal([new ReleaseCall(bad.Id, firstLease, TimeSpan.FromSeconds(30), Cancellable: false)], fake.Released);
        Assert.Equal(30, DeliveryWorker.UnexpectedFailureRetryDelaySeconds);
        Assert.Equal(
            [good.Id, later.Id],
            fake.Processed.Select(p => p.EventId).OrderBy(id => id == later.Id));
        var error = Assert.Single(h.Logged(LogLevel.Error));
        Assert.Equal("boom", error.Exception?.Message);
        Assert.Contains(bad.Id.ToString(), error.Message);
    }

    [Fact]
    public async Task Summaries_are_logged_at_information_and_lost_leases_at_warning()
    {
        ClaimedEvent ok = FakeDeliveryService.Event(), lost = FakeDeliveryService.Event();
        var fake = new FakeDeliveryService
        {
            OnClaim = n => n == 1 ? [ok, lost] : [],
            OnProcess = (evt, _) => Task.FromResult(FakeDeliveryService.Delivered(evt, leaseLost: evt == lost))
        };
        await using var h = new Harness(fake);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => fake.Processed.Count == 2, Deadline, "both events are processed");
        await h.Worker.StopAsync(Ct);

        Assert.Contains(h.Logged(LogLevel.Information), e => e.Message.Contains(ok.Id.ToString()));
        var warning = Assert.Single(h.Logged(LogLevel.Warning));
        Assert.Contains(lost.Id.ToString(), warning.Message);
    }

    [Fact]
    public async Task Claim_failure_is_logged_and_claiming_resumes_after_five_seconds()
    {
        var evt = FakeDeliveryService.Event();
        var fake = new FakeDeliveryService
        {
            OnClaim = n => n switch { 1 => throw new InvalidOperationException("db down"), 2 => [evt], _ => [] }
        };
        await using var h = new Harness(fake);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => fake.Processed.Count == 1, TimeSpan.FromSeconds(15), "the event is processed after the backoff");
        await h.Worker.StopAsync(Ct);

        var gap = Stopwatch.GetElapsedTime(fake.Claims[0].Timestamp, fake.Claims[1].Timestamp);
        Assert.True(gap >= TimeSpan.FromSeconds(4.9), $"second claim came after {gap}");
        var error = Assert.Single(h.Logged(LogLevel.Error));
        Assert.Equal("db down", error.Exception?.Message);
    }

    [Fact]
    public async Task Stopping_during_the_claim_backoff_returns_promptly()
    {
        var fake = new FakeDeliveryService { OnClaim = _ => throw new InvalidOperationException("db down") };
        await using var h = new Harness(fake);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => h.Logged(LogLevel.Error).Any(), Deadline, "the claim failure is logged");
        var stopping = Stopwatch.StartNew();
        await h.Worker.StopAsync(Ct);

        Assert.True(stopping.Elapsed < TimeSpan.FromSeconds(3), $"stop took {stopping.Elapsed}");
        Assert.True(h.Worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Single(fake.Claims);
    }

    [Fact]
    public async Task Stop_lets_in_flight_deliveries_finish_and_releases_events_not_yet_started()
    {
        ClaimedEvent inFlight = FakeDeliveryService.Event(), waiting = FakeDeliveryService.Event();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakeDeliveryService
        {
            OnClaim = n => n == 1 ? [inFlight, waiting] : [],
            OnProcess = async (evt, _) =>
            {
                await gate.Task;
                return FakeDeliveryService.Delivered(evt);
            }
        };
        await using var h = new Harness(fake, maxParallelism: 1);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => fake.Started.Count == 1, Deadline, "the first delivery is in flight");
        var stop = h.Worker.StopAsync(Ct);     // requests the stop synchronously; the host timeout never elapses
        gate.SetResult();
        await stop;

        Assert.Equal([new ProcessCall(inFlight.Id, fake.Claims[0].LeaseId, CancelledOnReturn: false)], fake.Processed);
        Assert.Equal([new ReleaseCall(waiting.Id, fake.Claims[0].LeaseId, TimeSpan.Zero, Cancellable: false)], fake.Released);
        Assert.Single(fake.Claims);
    }

    [Fact]
    public async Task Shutdown_timeout_cancels_in_flight_deliveries_and_releases_them()
    {
        var evt = FakeDeliveryService.Event();
        var fake = new FakeDeliveryService
        {
            OnClaim = n => n == 1 ? [evt] : [],
            OnProcess = async (e, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return FakeDeliveryService.Delivered(e);
            }
        };
        await using var h = new Harness(fake);

        await h.Worker.StartAsync(Ct);
        await Poll.UntilAsync(() => fake.Started.Count == 1, Deadline, "the delivery is in flight");
        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await h.Worker.StopAsync(shutdownTimeout.Token);

        Assert.Empty(fake.Processed);
        Assert.Equal([new ReleaseCall(evt.Id, fake.Claims[0].LeaseId, TimeSpan.Zero, Cancellable: false)], fake.Released);
        Assert.Empty(h.Logged(LogLevel.Error));
    }
}
