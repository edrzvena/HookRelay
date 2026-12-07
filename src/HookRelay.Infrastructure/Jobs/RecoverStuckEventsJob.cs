using HookRelay.Core.Interfaces.Services;
using Microsoft.Extensions.Logging;

namespace HookRelay.Infrastructure.Jobs;

public class RecoverStuckEventsJob(IMaintenanceService maintenance, ILogger<RecoverStuckEventsJob> logger)
{
    public async Task RunAsync(CancellationToken ct)
    {
        var recovered = await maintenance.RecoverStuckAsync(ct);
        if (recovered > 0) logger.LogWarning("Recovered {Count} events with an expired delivery lease.", recovered);
        else logger.LogDebug("No events with an expired delivery lease.");
    }
}
