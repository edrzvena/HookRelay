using HookRelay.Core.Policies;

namespace HookRelay.Core.Services;

public sealed record DeliverySettings(RetrySettings Retry, int BatchSize, TimeSpan Lease);
