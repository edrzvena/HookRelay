namespace HookRelay.Infrastructure.Options;

public sealed class DeliveryOptions
{
    public const string SectionName = "Delivery";

    public double BaseDelaySeconds { get; set; } = 5;
    public double MaxDelaySeconds { get; set; } = 3600;
    public int MaxAttemptsPerCycle { get; set; } = 8;
    public double TimeoutSeconds { get; set; } = 10;
    public double LeaseSeconds { get; set; } = 60;
    public int BatchSize { get; set; } = 20;
    public int MaxResponseBodyBytes { get; set; } = 8192;
}
