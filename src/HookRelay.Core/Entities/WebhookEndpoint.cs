namespace HookRelay.Core.Entities;

public class WebhookEndpoint
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string TargetUrl { get; set; } = string.Empty;
    public bool IsPaused { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ArchivedAt { get; set; }
}
