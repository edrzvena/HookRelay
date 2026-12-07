namespace HookRelay.Worker;

public sealed class DeliveryWorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>Sleep between claims when nothing is due.</summary>
    public int PollIntervalMs { get; set; } = 1000;

    /// <summary>Deliveries in flight at once within one claimed batch.</summary>
    public int MaxParallelism { get; set; } = 8;
}
