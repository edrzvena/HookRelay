using HookRelay.Infrastructure.Providers;

namespace HookRelay.Tests.Unit.Infrastructure;

public class SecureTokenGeneratorTests
{
    [Fact]
    public void Tokens_are_22_char_base64url_and_distinct()
    {
        var sut = new SecureTokenGenerator();
        var tokens = Enumerable.Range(0, 200).Select(_ => sut.NewToken()).ToList();

        Assert.All(tokens, t =>
        {
            Assert.Equal(22, t.Length);
            Assert.Matches("^[A-Za-z0-9_-]{22}$", t);
        });
        Assert.Equal(200, tokens.Distinct().Count());
    }
}
