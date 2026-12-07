using HookRelay.Core.Interfaces.Providers;

namespace HookRelay.Infrastructure.Providers;

public sealed class SystemRandomSource : IRandomSource
{
    public double NextDouble() => Random.Shared.NextDouble();
}
