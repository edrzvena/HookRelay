using System.Globalization;

namespace HookRelay.Core.Policies;

public static class RetryAfterParser
{
    public static TimeSpan? Parse(string? headerValue, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(headerValue)) return null;
        var value = headerValue.Trim();

        if (value.All(char.IsAsciiDigit))
        {
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                ? TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.MaxValue.TotalSeconds / 2))
                : TimeSpan.MaxValue;
        }

        if (DateTime.TryParseExact(value, "r", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date))
        {
            var delta = date - nowUtc;
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        return null;
    }
}
