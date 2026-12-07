using HookRelay.Core.Enums;

namespace HookRelay.Core.Entities;

public class DeliveryAttempt
{
    public Guid Id { get; set; }
    public Guid EventId { get; set; }
    public int AttemptNumber { get; set; }
    public AttemptTrigger Trigger { get; set; }
    public DateTime StartedAt { get; set; }
    public int DurationMs { get; set; }
    public AttemptOutcome Outcome { get; set; }
    public int? StatusCode { get; set; }
    public List<HeaderEntry> ResponseHeaders { get; set; } = [];
    public string? ResponseBody { get; set; }
    public bool ResponseBodyTruncated { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime? ScheduledNextAttemptAt { get; set; }
}
