namespace HookRelay.Infrastructure.Options;

/// <summary>Demo endpoint created at Web startup so the simulator works out of the box. Off unless configured.</summary>
public sealed class SeedOptions
{
    public const string SectionName = "Seed:DemoEndpoint";

    public bool Enabled { get; set; }
    public string Name { get; set; } = "FakeShop Payments";
    public string Token { get; set; } = string.Empty;
    public string TargetUrl { get; set; } = string.Empty;
}
