using HookRelay.Core.Policies;
using HookRelay.Core.Services;
using HookRelay.Infrastructure;
using HookRelay.Infrastructure.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HookRelay.Tests.Unit.Infrastructure;

public class DependencyInjectionTests
{
    private const string UnusedConnectionString = "Server=unused;Database=unused";

    [Fact]
    public void Delivery_section_configures_settings_and_http_timeout()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = UnusedConnectionString,
            ["Delivery:BaseDelaySeconds"] = "2",
            ["Delivery:MaxDelaySeconds"] = "30",
            ["Delivery:MaxAttemptsPerCycle"] = "6",
            ["Delivery:BatchSize"] = "9",
            ["Delivery:LeaseSeconds"] = "45",
            ["Delivery:TimeoutSeconds"] = "4"
        }).Build();

        using var sp = new ServiceCollection().AddInfrastructure(config).BuildServiceProvider();

        AssertSettings(sp, new RetrySettings(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30), 6), 9, 45, 4);
    }

    [Fact]
    public void Options_configured_after_registration_apply_to_settings_and_http_timeout()
    {
        var config = new ConfigurationManager();
        config["ConnectionStrings:Default"] = UnusedConnectionString;
        var services = new ServiceCollection().AddInfrastructure(config);

        // Both late paths a host or test can use: configuration added afterwards, and Configure<DeliveryOptions>.
        config.AddInMemoryCollection(new Dictionary<string, string?> { ["Delivery:BatchSize"] = "7" });
        services.Configure<DeliveryOptions>(o =>
        {
            o.BaseDelaySeconds = 0.1;
            o.MaxDelaySeconds = 0.2;
            o.MaxAttemptsPerCycle = 3;
            o.LeaseSeconds = 1.5;
            o.TimeoutSeconds = 2.5;
        });
        using var sp = services.BuildServiceProvider();

        AssertSettings(sp, new RetrySettings(TimeSpan.FromSeconds(0.1), TimeSpan.FromSeconds(0.2), 3), 7, 1.5, 2.5);
    }

    private static void AssertSettings(
        ServiceProvider sp, RetrySettings retry, int batchSize, double leaseSeconds, double timeoutSeconds)
    {
        Assert.Equal(retry, sp.GetRequiredService<RetrySettings>());
        var delivery = sp.GetRequiredService<DeliverySettings>();
        Assert.Same(sp.GetRequiredService<RetrySettings>(), delivery.Retry);
        Assert.Equal(batchSize, delivery.BatchSize);
        Assert.Equal(TimeSpan.FromSeconds(leaseSeconds), delivery.Lease);
        Assert.Equal(TimeSpan.FromSeconds(timeoutSeconds),
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("delivery").Timeout);
    }
}
