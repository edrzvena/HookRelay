using HookRelay.Core.Entities;

namespace HookRelay.Core.Dtos;

public sealed record OutboundRequest(string Method, Uri Url, IReadOnlyList<HeaderEntry> Headers, byte[] Body, string? ContentType);
