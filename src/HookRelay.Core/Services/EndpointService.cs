using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Interfaces.Providers;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Core.Mappers;
using HookRelay.Core.Policies;

namespace HookRelay.Core.Services;

public class EndpointService(
    IEndpointRepository endpoints, IUnitOfWork uow, ITokenGenerator tokens, TimeProvider clock) : IEndpointService
{
    public const int MaxNameLength = 100;
    public const string ArchivedMessage = "Endpoint is archived.";

    public async Task<IReadOnlyList<EndpointSummaryDto>> ListAsync(CancellationToken ct)
    {
        var list = await endpoints.ListAsync(ct);
        var result = new List<EndpointSummaryDto>(list.Count);
        foreach (var e in list)
            result.Add(new EndpointSummaryDto(e.ToDto(), await endpoints.GetStatusCountsAsync(e.Id, ct)));
        return result;
    }

    public Task<IReadOnlyList<EndpointNameDto>> ListNamesAsync(CancellationToken ct) => endpoints.ListNamesAsync(ct);

    public async Task<EndpointDto> GetAsync(Guid id, CancellationToken ct) => (await LoadAsync(id, ct)).ToDto();

    public async Task<EndpointDto> CreateAsync(SaveEndpointRequest request, CancellationToken ct)
    {
        var (name, url) = Validate(request);
        var endpoint = new WebhookEndpoint
        {
            Id = Guid.NewGuid(),
            Name = name,
            Token = tokens.NewToken(),
            TargetUrl = url,
            CreatedAt = clock.GetUtcNow().UtcDateTime
        };
        endpoints.Add(endpoint);
        await uow.SaveChangesAsync(ct);
        return endpoint.ToDto();
    }

    public async Task UpdateAsync(Guid id, SaveEndpointRequest request, CancellationToken ct)
    {
        var (name, url) = Validate(request);
        var endpoint = await LoadActiveAsync(id, ct);
        endpoint.Name = name;
        endpoint.TargetUrl = url;
        await uow.SaveChangesAsync(ct);
    }

    public async Task SetPausedAsync(Guid id, bool paused, CancellationToken ct)
    {
        var endpoint = await LoadActiveAsync(id, ct);
        endpoint.IsPaused = paused;
        await uow.SaveChangesAsync(ct);
    }

    public async Task ArchiveAsync(Guid id, CancellationToken ct)
    {
        var endpoint = await LoadAsync(id, ct);
        if (endpoint.ArchivedAt is not null) return;
        if (await endpoints.HasNonFinalEventsAsync(id, ct))
            throw new BusinessException("Endpoint still has events in flight.");
        endpoint.ArchivedAt = clock.GetUtcNow().UtcDateTime;
        await uow.SaveChangesAsync(ct);
    }

    private async Task<WebhookEndpoint> LoadAsync(Guid id, CancellationToken ct) =>
        await endpoints.GetByIdAsync(id, ct) ?? throw new NotFoundException($"Endpoint {id} was not found.");

    private async Task<WebhookEndpoint> LoadActiveAsync(Guid id, CancellationToken ct)
    {
        var endpoint = await LoadAsync(id, ct);
        if (endpoint.ArchivedAt is not null) throw new BusinessException(ArchivedMessage);
        return endpoint;
    }

    private static (string Name, string Url) Validate(SaveEndpointRequest request)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) throw new BusinessException("Name is required.");
        if (name.Length > MaxNameLength) throw new BusinessException($"Name must be at most {MaxNameLength} characters.");
        return (name, TargetUrlPolicy.Validate(request.TargetUrl));
    }
}
