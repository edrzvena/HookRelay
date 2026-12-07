using HookRelay.Core.Dtos;

namespace HookRelay.Core.Interfaces.Services;

public interface IIngestService
{
    /// <summary>Stores the webhook durably and returns the new event id.</summary>
    /// <exception cref="Exceptions.NotFoundException">Unknown or archived token.</exception>
    Task<Guid> IngestAsync(IncomingWebhook request, CancellationToken ct);

    /// <summary>
    /// Stores a dashboard test event for the endpoint: POST, JSON body, marked <c>IsTest</c>, delivered like any other.
    /// </summary>
    /// <exception cref="Exceptions.NotFoundException">Unknown or archived endpoint.</exception>
    /// <exception cref="Exceptions.BusinessException">Body is empty or not valid JSON.</exception>
    Task<Guid> SendTestAsync(Guid endpointId, byte[] body, CancellationToken ct);
}
