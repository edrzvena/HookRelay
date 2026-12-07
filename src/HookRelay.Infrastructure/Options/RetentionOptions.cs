namespace HookRelay.Infrastructure.Options;

public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    public int DeliveredRetentionDays { get; set; } = 30;
}
