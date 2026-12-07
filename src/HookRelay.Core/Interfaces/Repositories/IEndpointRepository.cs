using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;

namespace HookRelay.Core.Interfaces.Repositories;

public interface IEndpointRepository
{
    Task<WebhookEndpoint?> GetByTokenAsync(string token, CancellationToken ct);
    Task<WebhookEndpoint?> GetByIdAsync(Guid id, CancellationToken ct);
    void Add(WebhookEndpoint endpoint);

    /// <summary>Read-only (untracked) list of all endpoints, archived included, newest first.</summary>
    Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct);

    /// <summary>Id, name and archived flag of every endpoint in one query, newest first; no counts.</summary>
    Task<IReadOnlyList<EndpointNameDto>> ListNamesAsync(CancellationToken ct);

    /// <summary>Event counts per status (every status present, zero when none), for one endpoint or all.</summary>
    Task<IReadOnlyDictionary<EventStatus, int>> GetStatusCountsAsync(Guid? endpointId, CancellationToken ct);

    /// <summary>Whether the endpoint has events that are Pending, Delivering or Retrying.</summary>
    Task<bool> HasNonFinalEventsAsync(Guid endpointId, CancellationToken ct);
}
