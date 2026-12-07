using HookRelay.Core.Interfaces.Providers;

namespace HookRelay.Core.Policies;

public sealed class BackoffCalculator(RetrySettings settings, IRandomSource random)
{
    private const int MaxExponent = 60;

    public TimeSpan NextDelay(int cycleAttemptNumber, TimeSpan? retryAfter)
    {
        var exponent = Math.Clamp(cycleAttemptNumber - 1, 0, MaxExponent);
        var cap = settings.MaxDelay.TotalSeconds;
        var exp = Math.Min(cap, settings.BaseDelay.TotalSeconds * Math.Pow(2, exponent));
        var delay = TimeSpan.FromSeconds(exp * random.NextDouble());

        if (retryAfter is { } floor)
        {
            var capped = floor < settings.MaxDelay ? floor : settings.MaxDelay;
            if (capped > delay) delay = capped;
        }

        return delay;
    }
}
