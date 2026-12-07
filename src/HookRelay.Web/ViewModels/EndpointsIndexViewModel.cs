using HookRelay.Core.Dtos;

namespace HookRelay.Web.ViewModels;

/// <param name="IngestBaseUrl">Scheme and host of the current request, e.g. <c>http://localhost:5080</c>.</param>
public sealed record EndpointsIndexViewModel(
    IReadOnlyList<EndpointSummaryDto> Active, IReadOnlyList<EndpointSummaryDto> Archived, bool ShowArchived,
    string IngestBaseUrl);
