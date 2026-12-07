using System.Text.Json;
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
    private const string JsonContentType = "application/json";

    public async Task<Guid> IngestAsync(IncomingWebhook request, CancellationToken ct)
    {
        var endpoint = await endpoints.GetByTokenAsync(request.Token, ct);
        if (endpoint is null || endpoint.ArchivedAt is not null)
            throw new NotFoundException("Unknown endpoint token.");

        return await StoreAsync(endpoint.Id, request.Method, request.Path, request.QueryString, request.Headers,
            request.Body, request.ContentType, request.SourceIp, isTest: false, ct);
    }

    public async Task<Guid> SendTestAsync(Guid endpointId, byte[] body, CancellationToken ct)
    {
        var endpoint = await endpoints.GetByIdAsync(endpointId, ct);
        if (endpoint is null || endpoint.ArchivedAt is not null)
            throw new NotFoundException("Endpoint not found.");

        if (!IsJson(body)) throw new BusinessException("Body must be valid JSON.");

        HeaderEntry[] headers = [new("Content-Type", JsonContentType), new("User-Agent", "HookRelay-Test")];
        return await StoreAsync(endpoint.Id, "POST", "", "", headers, body, JsonContentType, sourceIp: null,
            isTest: true, ct);
    }

    // A paused endpoint still stores: events wait until it is resumed.
    private async Task<Guid> StoreAsync(
        Guid endpointId, string method, string path, string queryString, IEnumerable<HeaderEntry> headers,
        byte[] body, string? contentType, string? sourceIp, bool isTest, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var evt = new WebhookEvent
        {
            EndpointId = endpointId,
            ReceivedAt = now,
            Method = method,
            Path = path,
            QueryString = queryString,
            Headers = [.. headers],
            Body = body,
            ContentType = contentType,
            SourceIp = sourceIp,
            Status = EventStatus.Pending,
            AttemptCount = 0,
            NextAttemptAt = now,
            NextTrigger = AttemptTrigger.Automatic,
            IsTest = isTest
        };
        events.Add(evt);
        await uow.SaveChangesAsync(ct);
        return evt.Id;
    }

    private static bool IsJson(byte[] body)
    {
        if (body.Length == 0) return false;
        try
        {
            using var _ = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
