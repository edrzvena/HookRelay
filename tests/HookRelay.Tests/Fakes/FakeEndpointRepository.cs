using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Repositories;

namespace HookRelay.Tests.Fakes;

public sealed class FakeEndpointRepository : IEndpointRepository
{
    public List<WebhookEndpoint> Items { get; } = [];

    public Task<WebhookEndpoint?> GetByTokenAsync(string token, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(e => e.Token == token));

    public Task<WebhookEndpoint?> GetByIdAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(e => e.Id == id));

    public void Add(WebhookEndpoint endpoint) => Items.Add(endpoint);

    /// <summary>Endpoints for which <see cref="HasNonFinalEventsAsync"/> answers true.</summary>
    public HashSet<Guid> EndpointsWithNonFinalEvents { get; } = [];

    public Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<WebhookEndpoint>>(Items.ToList());

    public Task<IReadOnlyList<EndpointNameDto>> ListNamesAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<EndpointNameDto>>(
            Items.Select(e => new EndpointNameDto(e.Id, e.Name, e.ArchivedAt is not null)).ToList());

    public Task<IReadOnlyDictionary<EventStatus, int>> GetStatusCountsAsync(Guid? endpointId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<EventStatus, int>>(
            Enum.GetValues<EventStatus>().ToDictionary(s => s, _ => 0));

    public Task<bool> HasNonFinalEventsAsync(Guid endpointId, CancellationToken ct) =>
        Task.FromResult(EndpointsWithNonFinalEvents.Contains(endpointId));
}
