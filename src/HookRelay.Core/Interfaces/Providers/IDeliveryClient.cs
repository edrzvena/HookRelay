using HookRelay.Core.Dtos;

namespace HookRelay.Core.Interfaces.Providers;

public interface IDeliveryClient
{
    /// <summary>Sends the request and classifies the result. Caller cancellation propagates as <see cref="OperationCanceledException"/>.</summary>
    Task<DeliveryResult> SendAsync(OutboundRequest request, CancellationToken ct);
}
