using HookRelay.Core.Policies;

namespace HookRelay.Tests.Unit.Policies;

public class RetryAfterParserTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("120", 120)]
    [InlineData("0", 0)]
    [InlineData("Thu, 26 Nov 2026 10:00:30 GMT", 30)]
    [InlineData("Thu, 26 Nov 2026 09:00:00 GMT", 0)]
    public void Parses(string value, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), RetryAfterParser.Parse(value, Now));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("-5")]
    [InlineData("1.5")]
    public void Ignores_invalid(string? value) => Assert.Null(RetryAfterParser.Parse(value, Now));

    [Fact]
    public void Huge_delta_does_not_throw() =>
        Assert.NotNull(RetryAfterParser.Parse("99999999999999999999999", Now));
}
