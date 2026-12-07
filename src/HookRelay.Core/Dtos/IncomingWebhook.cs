using HookRelay.Core.Entities;

namespace HookRelay.Core.Dtos;

public sealed record IncomingWebhook(
    string Token,
    string Method,
    string Path,
    string QueryString,
    IReadOnlyList<HeaderEntry> Headers,
    byte[] Body,
    string? ContentType,
    string? SourceIp);
