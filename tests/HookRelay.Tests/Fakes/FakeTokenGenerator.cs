using HookRelay.Core.Interfaces.Providers;

namespace HookRelay.Tests.Fakes;

public sealed class FakeTokenGenerator(string token = "fake-token") : ITokenGenerator
{
    public string NewToken() => token;
}
