using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Interfaces.Services;

namespace HookRelay.Core.Services;

public class IngestService(
    IEndpointRepository endpoints,
    IEventRepository events,
    IUnitOfWork uow,
    TimeProvider clock) : IIngestService
{
    public async Task<Guid> IngestAsync(IncomingWebhook request, CancellationToken ct)
    {
        var endpoint = await endpoints.GetByTokenAsync(request.Token, ct);
        if (endpoint is null || endpoint.ArchivedAt is not null)
            throw new NotFoundException("Unknown endpoint token.");

        // A paused endpoint still stores: events wait until it is resumed.
        var now = clock.GetUtcNow().UtcDateTime;
        var evt = new WebhookEvent
        {
            EndpointId = endpoint.Id,
            ReceivedAt = now,
            Method = request.Method,
            Path = request.Path,
            QueryString = request.QueryString,
            Headers = [.. request.Headers],
            Body = request.Body,
            ContentType = request.ContentType,
            SourceIp = request.SourceIp,
            Status = EventStatus.Pending,
            AttemptCount = 0,
            NextAttemptAt = now,
            NextTrigger = AttemptTrigger.Automatic
        };
        events.Add(evt);
        await uow.SaveChangesAsync(ct);
        return evt.Id;
    }
}
