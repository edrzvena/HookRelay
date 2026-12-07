using HookRelay.Core.Dtos;

namespace HookRelay.Core.Interfaces.Services;

public interface IEndpointService
{
    Task<IReadOnlyList<EndpointSummaryDto>> ListAsync(CancellationToken ct);
    /// <summary>Cheap names-only list (one query, no counts) for filter dropdowns.</summary>
    Task<IReadOnlyList<EndpointNameDto>> ListNamesAsync(CancellationToken ct);
    Task<EndpointDto> GetAsync(Guid id, CancellationToken ct);
    Task<EndpointDto> CreateAsync(SaveEndpointRequest request, CancellationToken ct);
    Task UpdateAsync(Guid id, SaveEndpointRequest request, CancellationToken ct);
    Task SetPausedAsync(Guid id, bool paused, CancellationToken ct);
    Task ArchiveAsync(Guid id, CancellationToken ct);
}
