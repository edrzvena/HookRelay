using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

/// <summary>Page is at least 1 and PageSize is clamped to 1..100, whatever the caller passes.</summary>
public sealed record EventFilter(EventStatus? Status, Guid? EndpointId, int Page = 1, int PageSize = 25)
{
    public const int MaxPageSize = 100;

    public int Page { get; init; } = Math.Max(1, Page);
    public int PageSize { get; init; } = Math.Clamp(PageSize, 1, MaxPageSize);
}
