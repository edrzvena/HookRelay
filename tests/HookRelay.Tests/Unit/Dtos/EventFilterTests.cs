using HookRelay.Core.Dtos;

namespace HookRelay.Tests.Unit.Dtos;

public class EventFilterTests
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(-5, -1, 1, 1)]
    [InlineData(3, 25, 3, 25)]
    [InlineData(2, 100, 2, 100)]
    [InlineData(2, 101, 2, 100)]
    [InlineData(2, int.MaxValue, 2, 100)]
    public void Page_is_at_least_1_and_size_is_clamped(int page, int size, int expectedPage, int expectedSize)
    {
        var f = new EventFilter(null, null, page, size);
        Assert.Equal(expectedPage, f.Page);
        Assert.Equal(expectedSize, f.PageSize);
    }

    [Fact]
    public void Defaults_are_page_1_size_25() => Assert.Equal((1, 25), (new EventFilter(null, null).Page, new EventFilter(null, null).PageSize));
}
