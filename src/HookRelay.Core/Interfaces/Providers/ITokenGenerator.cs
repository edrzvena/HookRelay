namespace HookRelay.Core.Interfaces.Providers;

public interface ITokenGenerator
{
    /// <summary>A fresh unguessable URL-safe token (22 chars: 16 random bytes, base64url).</summary>
    string NewToken();
}
