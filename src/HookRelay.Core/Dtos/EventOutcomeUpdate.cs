using HookRelay.Core.Enums;

namespace HookRelay.Core.Dtos;

/// <summary>New delivery state of an event after an attempt, applied only while the worker still owns the lease.</summary>
public sealed record EventOutcomeUpdate(
    EventStatus Status, int AttemptCount, int CycleAttemptCount, DateTime NextAttemptAt, DateTime? DeliveredAt, string? LastError);
