using HookRelay.Core.Enums;

namespace HookRelay.Infrastructure.Repositories;

internal static class StatusCounts
{
    /// <summary>Adds a zero for every status missing from <paramref name="counts"/>.</summary>
    public static IReadOnlyDictionary<EventStatus, int> Complete(Dictionary<EventStatus, int> counts)
    {
        foreach (var status in Enum.GetValues<EventStatus>())
            counts.TryAdd(status, 0);
        return counts;
    }
}
