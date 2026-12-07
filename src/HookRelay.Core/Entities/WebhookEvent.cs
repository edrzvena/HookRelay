using HookRelay.Core.Enums;

namespace HookRelay.Core.Entities;

public class WebhookEvent
{
    public Guid Id { get; set; }
    public Guid EndpointId { get; set; }
    public WebhookEndpoint? Endpoint { get; set; }
    public DateTime ReceivedAt { get; set; }
    public string Method { get; set; } = string.Empty;

    /// <summary>Sub-path after the token: empty, or starting with '/'.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Raw query string without the leading '?', or empty.</summary>
    public string QueryString { get; set; } = string.Empty;

    public List<HeaderEntry> Headers { get; set; } = [];
    public byte[] Body { get; set; } = [];
    public string? ContentType { get; set; }
    public string? SourceIp { get; set; }
    public EventStatus Status { get; set; }
    public int AttemptCount { get; set; }
    public int CycleAttemptCount { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public AttemptTrigger NextTrigger { get; set; }
    public string? LockedBy { get; set; }
    public DateTime? LockedUntil { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public string? LastError { get; set; }

    /// <summary>Created from the dashboard's "Send test event"; forwarded with <c>X-HookRelay-Test: true</c>.</summary>
    public bool IsTest { get; set; }

    public byte[] RowVersion { get; set; } = [];
    public List<DeliveryAttempt> Attempts { get; set; } = [];
}
