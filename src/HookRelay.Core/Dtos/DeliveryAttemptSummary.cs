using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

/// <summary>What happened to one claimed event; <paramref name="LeaseLost"/> means another worker owns it now.</summary>
public sealed record DeliveryAttemptSummary(
    Guid EventId, int AttemptNumber, AttemptOutcome Outcome, int? StatusCode, EventStatus NewStatus,
    DateTime? NextAttemptAt, bool LeaseLost);
