using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

/// <param name="SuccessRate24h">delivered / (delivered + failed) among events received in the last 24 h; null when that is 0.</param>
public sealed record DashboardStatsDto(
    IReadOnlyDictionary<EventStatus, int> CountsByStatus, int Received24h, int Delivered24h, int Failed24h,
    double? SuccessRate24h);
