using Hangfire;
using HookRelay.Infrastructure.Jobs;

namespace HookRelay.Worker;

/// <summary>Registers the maintenance jobs at startup. Idempotent: AddOrUpdate overwrites the same ids.</summary>
public sealed class RecurringJobsRegistrar(IRecurringJobManager jobs) : IHostedService
{
    public const string RecoverStuckId = "recover-stuck-events";
    public const string RetentionId = "retention";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        jobs.AddOrUpdate<RecoverStuckEventsJob>(RecoverStuckId, j => j.RunAsync(CancellationToken.None), Cron.Minutely());
        jobs.AddOrUpdate<RetentionJob>(RetentionId, j => j.RunAsync(CancellationToken.None), Cron.Daily());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
