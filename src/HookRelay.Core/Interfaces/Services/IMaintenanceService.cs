namespace HookRelay.Core.Interfaces.Services;

public interface IMaintenanceService
{
    /// <summary>Returns events whose delivery lease expired (a crashed worker) to Retrying, due now. Returns the count.</summary>
    Task<int> RecoverStuckAsync(CancellationToken ct);

    /// <summary>Deletes Delivered events older than the retention period, attempts included. Returns the count.</summary>
    Task<int> ApplyRetentionAsync(CancellationToken ct);
}
