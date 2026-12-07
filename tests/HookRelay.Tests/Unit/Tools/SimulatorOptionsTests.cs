using HookRelay.Simulator;

namespace HookRelay.Tests.Unit.Tools;

public class SimulatorOptionsTests
{
    [Fact]
    public void No_arguments_gives_defaults()
    {
        var result = SimulatorOptions.Parse([]);

        Assert.Null(result.Error);
        var o = result.Options!;
        Assert.Equal(new Uri("http://web:8080/in/demo-fakeshop-payments"), o.Url);
        Assert.Equal(10, o.Count);
        Assert.Equal(2, o.Rate);
        Assert.False(o.Continuous);
    }

    [Fact]
    public void All_flags_are_parsed()
    {
        var result = SimulatorOptions.Parse(
            ["--url", "http://localhost:5080/in/abc", "--count", "5", "--rate", "0.5", "--continuous"]);

        Assert.Null(result.Error);
        var o = result.Options!;
        Assert.Equal(new Uri("http://localhost:5080/in/abc"), o.Url);
        Assert.Equal(5, o.Count);
        Assert.Equal(0.5, o.Rate);
        Assert.True(o.Continuous);
    }

    [Theory]
    [InlineData("--count", "0")]
    [InlineData("--count", "abc")]
    [InlineData("--rate", "0")]
    [InlineData("--rate", "-1")]
    [InlineData("--url", "not-a-url")]
    [InlineData("--url", "ftp://host/in/x")]
    [InlineData("--bogus", "1")]
    public void Invalid_input_is_an_error(string flag, string value)
    {
        var result = SimulatorOptions.Parse([flag, value]);

        Assert.Null(result.Options);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Fact]
    public void Flag_without_value_is_an_error()
    {
        var result = SimulatorOptions.Parse(["--count"]);

        Assert.Null(result.Options);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Help_flag_is_reported()
    {
        Assert.True(SimulatorOptions.Parse(["--help"]).ShowHelp);
    }
}
