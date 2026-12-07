namespace HookRelay.Core.Policies;

public sealed record RetrySettings(TimeSpan BaseDelay, TimeSpan MaxDelay, int MaxAttemptsPerCycle);
