using System.Buffers.Text;
using System.Security.Cryptography;
using HookRelay.Core.Interfaces.Providers;

namespace HookRelay.Infrastructure.Providers;

public sealed class SecureTokenGenerator : ITokenGenerator
{
    public string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
}
