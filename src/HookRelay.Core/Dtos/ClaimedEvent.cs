using HookRelay.Core.Entities;
using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

public sealed record ClaimedEvent(
    Guid Id, Guid EndpointId, string TargetUrl, string Method, string Path, string QueryString,
    IReadOnlyList<HeaderEntry> Headers, byte[] Body, string? ContentType,
    int AttemptCount, int CycleAttemptCount, AttemptTrigger NextTrigger, bool IsTest = false);
