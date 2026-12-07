using HookRelay.Core.Dtos;

namespace HookRelay.Core.Interfaces.Services;

public interface IEventService
{
    Task<PagedResult<EventListItemDto>> GetPageAsync(EventFilter filter, CancellationToken ct);
    Task<EventDetailDto> GetDetailAsync(Guid id, CancellationToken ct);

    /// <exception cref="Exceptions.ConcurrencyException">The event changed while it was being replayed.</exception>
    Task ReplayAsync(Guid id, CancellationToken ct);

    /// <returns>How many Failed events were requeued.</returns>
    Task<int> ReplayFailedAsync(Guid endpointId, CancellationToken ct);

    Task<DashboardStatsDto> GetStatsAsync(CancellationToken ct);
}
