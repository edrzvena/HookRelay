using HookRelay.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HookRelay.Tests.Integration.Infrastructure;

/// <summary>The real Web host on a per-test database. Runs in the "Testing" environment, not Development.</summary>
public sealed class HookRelayWebFactory(
    TestDatabase db, Action<IServiceCollection>? configure = null, IReadOnlyDictionary<string, string?>? settings = null)
    : WebApplicationFactory<WebAssemblyMarker>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", db.ConnectionString);
        builder.UseSetting("Demo:Seed", "false");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>()) builder.UseSetting(key, value);
        if (configure is not null) builder.ConfigureServices(configure);
    }
}
