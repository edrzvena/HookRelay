using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Interfaces.Services;

namespace HookRelay.Core.Services;

public class MaintenanceService(IEventRepository events, TimeProvider clock, RetentionSettings retention) : IMaintenanceService
{
    public Task<int> RecoverStuckAsync(CancellationToken ct) =>
        events.RecoverExpiredLeasesAsync(clock.GetUtcNow().UtcDateTime, ct);

    public Task<int> ApplyRetentionAsync(CancellationToken ct) =>
        events.DeleteDeliveredOlderThanAsync(
            clock.GetUtcNow().UtcDateTime.AddDays(-retention.DeliveredRetentionDays), ct);
}
