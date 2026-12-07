using HookRelay.Core.Interfaces.Providers;

namespace HookRelay.Tests.Fakes;

public sealed class FixedRandomSource(double value) : IRandomSource
{
    public double NextDouble() => value;
}
