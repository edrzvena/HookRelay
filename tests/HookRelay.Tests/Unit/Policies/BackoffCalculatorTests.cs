using HookRelay.Core.Policies;
using HookRelay.Tests.Fakes;

namespace HookRelay.Tests.Unit.Policies;

public class BackoffCalculatorTests
{
    private static BackoffCalculator Calc(double rnd) =>
        new(new RetrySettings(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30), 6), new FixedRandomSource(rnd));

    [Theory]
    [InlineData(1, 0.5, 1.0)]
    [InlineData(3, 0.5, 4.0)]
    [InlineData(10, 0.5, 15.0)]
    [InlineData(1, 0.0, 0.0)]
    public void NextDelay_uses_full_jitter(int attempt, double rnd, double expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), Calc(rnd).NextDelay(attempt, null));

    [Fact]
    public void RetryAfter_is_a_floor() =>
        Assert.Equal(TimeSpan.FromSeconds(20), Calc(0.1).NextDelay(1, TimeSpan.FromSeconds(20)));

    [Fact]
    public void RetryAfter_is_capped_by_MaxDelay() =>
        Assert.Equal(TimeSpan.FromSeconds(30), Calc(0.1).NextDelay(1, TimeSpan.FromDays(1)));

    [Fact]
    public void Huge_attempt_number_does_not_overflow() =>
        Assert.Equal(TimeSpan.FromSeconds(15), Calc(0.5).NextDelay(500, null));
}
