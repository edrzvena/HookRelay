using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

public sealed record EndpointDto(
    Guid Id, string Name, string Token, string TargetUrl, bool IsPaused, DateTime CreatedAt, DateTime? ArchivedAt);

public sealed record EndpointSummaryDto(EndpointDto Endpoint, IReadOnlyDictionary<EventStatus, int> Counts);

public sealed record EndpointNameDto(Guid Id, string Name, bool IsArchived);

public sealed record SaveEndpointRequest(string Name, string TargetUrl);
