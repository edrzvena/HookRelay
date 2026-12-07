using HookRelay.Core.Entities;
using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

public sealed record DeliveryResult(
    AttemptOutcome Outcome, int? StatusCode, IReadOnlyList<HeaderEntry> ResponseHeaders, string? ResponseBody,
    bool ResponseBodyTruncated, TimeSpan? RetryAfter, string? ErrorMessage, TimeSpan Duration);
