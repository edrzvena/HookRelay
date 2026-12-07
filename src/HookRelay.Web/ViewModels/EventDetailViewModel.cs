using HookRelay.Core.Dtos;
using HookRelay.Web.Formatting;

namespace HookRelay.Web.ViewModels;

public sealed record EventDetailViewModel(EventDetailDto Event, FormattedBody Body);
