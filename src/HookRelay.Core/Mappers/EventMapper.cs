using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;

namespace HookRelay.Core.Mappers;

public static class EventMapper
{
    public static DeliveryAttemptDto ToDto(this DeliveryAttempt a) => new(
        a.Id, a.AttemptNumber, a.Trigger, a.StartedAt, a.DurationMs, a.Outcome, a.StatusCode, a.ResponseHeaders,
        a.ResponseBody, a.ResponseBodyTruncated, a.ErrorMessage, a.ScheduledNextAttemptAt);

    /// <summary>Requires <see cref="WebhookEvent.Endpoint"/> and <see cref="WebhookEvent.Attempts"/> to be loaded.</summary>
    public static EventDetailDto ToDetailDto(this WebhookEvent e) => new(
        e.Id, e.EndpointId, e.Endpoint!.Name, e.Endpoint.TargetUrl, e.ReceivedAt, e.Method, e.Path, e.QueryString,
        e.Headers, e.Body, e.ContentType, e.SourceIp, e.Status, e.AttemptCount, e.NextAttemptAt, e.DeliveredAt,
        e.LastError, e.Attempts.OrderByDescending(a => a.AttemptNumber).Select(a => a.ToDto()).ToList(),
        e.Endpoint.ArchivedAt is not null, e.IsTest);
}
