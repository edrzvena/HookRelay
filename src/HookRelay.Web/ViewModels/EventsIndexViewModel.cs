using HookRelay.Core.Dtos;
using HookRelay.Core.Enums;

namespace HookRelay.Web.ViewModels;

public sealed record EventsIndexViewModel(
    PagedResult<EventListItemDto> Page, EventStatus? Status, Guid? EndpointId, IReadOnlyList<EndpointNameDto> Endpoints);
