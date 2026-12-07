using HookRelay.Core.Interfaces.Services;
using Microsoft.Extensions.Logging;

namespace HookRelay.Infrastructure.Jobs;

public class RetentionJob(IMaintenanceService maintenance, ILogger<RetentionJob> logger)
{
    public async Task RunAsync(CancellationToken ct)
    {
        var deleted = await maintenance.ApplyRetentionAsync(ct);
        logger.LogInformation("Retention removed {Count} delivered events.", deleted);
    }
}
