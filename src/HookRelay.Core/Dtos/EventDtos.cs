using HookRelay.Core.Entities;
using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

public sealed record EventListItemDto(
    Guid Id, Guid EndpointId, string EndpointName, DateTime ReceivedAt, string Method, string Path,
    EventStatus Status, int AttemptCount, DateTime NextAttemptAt, string? LastError, bool IsTest = false);

public sealed record DeliveryAttemptDto(
    Guid Id, int AttemptNumber, AttemptTrigger Trigger, DateTime StartedAt, int DurationMs, AttemptOutcome Outcome,
    int? StatusCode, IReadOnlyList<HeaderEntry> ResponseHeaders, string? ResponseBody, bool ResponseBodyTruncated,
    string? ErrorMessage, DateTime? ScheduledNextAttemptAt);

/// <summary>Attempts are ordered by <c>AttemptNumber</c> descending.</summary>
public sealed record EventDetailDto(
    Guid Id, Guid EndpointId, string EndpointName, string TargetUrl, DateTime ReceivedAt, string Method, string Path,
    string QueryString, IReadOnlyList<HeaderEntry> Headers, byte[] Body, string? ContentType, string? SourceIp,
    EventStatus Status, int AttemptCount, DateTime NextAttemptAt, DateTime? DeliveredAt, string? LastError,
    IReadOnlyList<DeliveryAttemptDto> Attempts, bool EndpointArchived, bool IsTest = false);
