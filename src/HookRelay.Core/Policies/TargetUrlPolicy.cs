using HookRelay.Core.Exceptions;

namespace HookRelay.Core.Policies;

/// <summary>An unusable target URL would make every delivery fail forever, so it is rejected up front.</summary>
public static class TargetUrlPolicy
{
    public const int MaxLength = 2048;

    /// <returns>The trimmed URL.</returns>
    /// <exception cref="BusinessException">Not an absolute http(s) URL with a host, no user-info, within the length limit.</exception>
    public static string Validate(string? url)
    {
        var trimmed = url?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxLength
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.Host.Length == 0
            || uri.UserInfo.Length != 0)
            throw new BusinessException(
                $"Target URL must be an absolute http or https URL (at most {MaxLength} characters, no user info).");
        return trimmed;
    }
}
