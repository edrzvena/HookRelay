using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;

namespace HookRelay.Core.Mappers;

public static class EndpointMapper
{
    public static EndpointDto ToDto(this WebhookEndpoint e) =>
        new(e.Id, e.Name, e.Token, e.TargetUrl, e.IsPaused, e.CreatedAt, e.ArchivedAt);
}
