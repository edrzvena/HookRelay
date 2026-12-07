using HookRelay.Core.Dtos;
using HookRelay.Core.Enums;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Interfaces.Services;

namespace HookRelay.Core.Services;

public class EventService(
    IEventRepository events, IEndpointRepository endpoints, IUnitOfWork uow, TimeProvider clock) : IEventService
{
    public Task<PagedResult<EventListItemDto>> GetPageAsync(EventFilter filter, CancellationToken ct) =>
        events.GetPageAsync(filter, ct);

    public async Task<EventDetailDto> GetDetailAsync(Guid id, CancellationToken ct) =>
        await events.GetDetailAsync(id, ct) ?? throw EventNotFound(id);

    public async Task ReplayAsync(Guid id, CancellationToken ct)
    {
        var evt = await events.GetByIdAsync(id, ct) ?? throw EventNotFound(id);
        if (evt.Status == EventStatus.Delivering)
            throw new BusinessException("Event is being delivered right now; try again in a moment.");
        // Claims skip archived endpoints, so a replay would never be delivered.
        if ((await endpoints.GetByIdAsync(evt.EndpointId, ct))?.ArchivedAt is not null)
            throw new BusinessException(EndpointService.ArchivedMessage);

        evt.Status = EventStatus.Pending;
        evt.CycleAttemptCount = 0;
        evt.NextAttemptAt = clock.GetUtcNow().UtcDateTime;
        evt.NextTrigger = AttemptTrigger.Replay;
        evt.DeliveredAt = null;
        evt.LastError = null;
        evt.LockedBy = null;
        evt.LockedUntil = null;
        await uow.SaveChangesAsync(ct);   // row-version conflict surfaces as ConcurrencyException
    }

    public async Task<int> ReplayFailedAsync(Guid endpointId, CancellationToken ct)
    {
        var endpoint = await endpoints.GetByIdAsync(endpointId, ct)
            ?? throw new NotFoundException($"Endpoint {endpointId} was not found.");
        if (endpoint.ArchivedAt is not null) throw new BusinessException(EndpointService.ArchivedMessage);
        return await events.RequeueFailedAsync(endpointId, clock.GetUtcNow().UtcDateTime, ct);
    }

    public Task<DashboardStatsDto> GetStatsAsync(CancellationToken ct) =>
        events.GetStatsAsync(clock.GetUtcNow().UtcDateTime.AddHours(-24), ct);

    private static NotFoundException EventNotFound(Guid id) => new($"Event {id} was not found.");
}
