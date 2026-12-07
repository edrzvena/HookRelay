using HookRelay.Core.Dtos;

namespace HookRelay.Core.Interfaces.Services;

public interface IIngestService
{
    /// <summary>Stores the webhook durably and returns the new event id.</summary>
    /// <exception cref="Exceptions.NotFoundException">Unknown or archived token.</exception>
    Task<Guid> IngestAsync(IncomingWebhook request, CancellationToken ct);
}
