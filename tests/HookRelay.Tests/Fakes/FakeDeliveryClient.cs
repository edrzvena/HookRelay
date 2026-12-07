using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Providers;

namespace HookRelay.Tests.Fakes;

public sealed class FakeDeliveryClient : IDeliveryClient
{
    public List<OutboundRequest> Requests { get; } = [];

    /// <summary>Scripts the response; defaults to 200 OK.</summary>
    public Func<OutboundRequest, CancellationToken, Task<DeliveryResult>> Handler { get; set; } =
        (_, _) => Task.FromResult(Ok());

    public static DeliveryResult Ok() =>
        new(AttemptOutcome.Success, 200, [new HeaderEntry("X-Resp", "1")], "ok", false, null, null, TimeSpan.FromMilliseconds(12));

    public static DeliveryResult Http(int status, TimeSpan? retryAfter = null) =>
        new(AttemptOutcome.HttpError, status, [], "err", false, retryAfter, null, TimeSpan.FromMilliseconds(5));

    public Task<DeliveryResult> SendAsync(OutboundRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Handler(request, ct);
    }
}
