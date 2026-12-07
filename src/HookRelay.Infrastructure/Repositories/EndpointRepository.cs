using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace HookRelay.Infrastructure.Repositories;

public class EndpointRepository(AppDbContext db) : IEndpointRepository
{
    public Task<WebhookEndpoint?> GetByTokenAsync(string token, CancellationToken ct) =>
        db.Endpoints.FirstOrDefaultAsync(e => e.Token == token, ct);

    public Task<WebhookEndpoint?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.Endpoints.FirstOrDefaultAsync(e => e.Id == id, ct);

    public void Add(WebhookEndpoint endpoint) => db.Endpoints.Add(endpoint);

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(CancellationToken ct) =>
        await db.Endpoints.AsNoTracking().OrderByDescending(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<EndpointNameDto>> ListNamesAsync(CancellationToken ct) =>
        await db.Endpoints.AsNoTracking().OrderByDescending(e => e.CreatedAt).ThenBy(e => e.Id)
            .Select(e => new EndpointNameDto(e.Id, e.Name, e.ArchivedAt != null)).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<EventStatus, int>> GetStatusCountsAsync(Guid? endpointId, CancellationToken ct)
    {
        var rows = await db.Events.AsNoTracking()
            .Where(e => endpointId == null || e.EndpointId == endpointId)
            .GroupBy(e => e.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return StatusCounts.Complete(rows.ToDictionary(r => r.Status, r => r.Count));
    }

    public Task<bool> HasNonFinalEventsAsync(Guid endpointId, CancellationToken ct) =>
        db.Events.AsNoTracking().AnyAsync(e => e.EndpointId == endpointId
            && (e.Status == EventStatus.Pending || e.Status == EventStatus.Delivering || e.Status == EventStatus.Retrying), ct);
}
