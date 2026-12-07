using Hangfire;
using Hangfire.SqlServer;
using HookRelay.Core.Interfaces.Providers;
using HookRelay.Core.Interfaces.Repositories;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Core.Policies;
using HookRelay.Core.Services;
using HookRelay.Infrastructure.Data;
using HookRelay.Infrastructure.Data.Seed;
using HookRelay.Infrastructure.Options;
using HookRelay.Infrastructure.Providers;
using HookRelay.Infrastructure.Repositories;
using HookRelay.Infrastructure.Jobs;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace HookRelay.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");

        services.AddDbContext<AppDbContext>(o => o.UseSqlServer(connectionString));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IEndpointRepository, EndpointRepository>();
        services.AddScoped<IEventRepository, EventRepository>();
        services.AddScoped<IIngestService, IngestService>();
        services.AddScoped<IEndpointService, EndpointService>();
        services.AddScoped<IEventService, EventService>();
        services.AddSingleton<ITokenGenerator, SecureTokenGenerator>();

        // Everything derived from DeliveryOptions is built from IOptions at resolution time, so configuration added
        // after this call (hosts, tests) applies to all of it consistently.
        services.Configure<DeliveryOptions>(configuration.GetSection(DeliveryOptions.SectionName));
        services.AddSingleton(sp =>
        {
            var delivery = Delivery(sp);
            return new RetrySettings(
                TimeSpan.FromSeconds(delivery.BaseDelaySeconds),
                TimeSpan.FromSeconds(delivery.MaxDelaySeconds),
                delivery.MaxAttemptsPerCycle);
        });
        services.AddSingleton(sp =>
        {
            var delivery = Delivery(sp);
            return new DeliverySettings(
                sp.GetRequiredService<RetrySettings>(), delivery.BatchSize, TimeSpan.FromSeconds(delivery.LeaseSeconds));
        });
        services.AddSingleton<IRandomSource, SystemRandomSource>();
        services.AddSingleton<BackoffCalculator>();
        services.AddHttpClient<IDeliveryClient, HttpDeliveryClient>("delivery", (sp, c) =>
                c.Timeout = TimeSpan.FromSeconds(Delivery(sp).TimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.None
            });
        services.AddScoped<IDeliveryService, DeliveryService>();

        services.Configure<RetentionOptions>(configuration.GetSection(RetentionOptions.SectionName));
        services.AddSingleton(sp => new RetentionSettings(sp.GetRequiredService<IOptions<RetentionOptions>>().Value.DeliveredRetentionDays));
        services.AddScoped<IMaintenanceService, MaintenanceService>();
        services.AddTransient<RecoverStuckEventsJob>();
        services.AddTransient<RetentionJob>();

        services.Configure<SeedOptions>(configuration.GetSection(SeedOptions.SectionName));
        services.AddScoped<DemoSeeder>();
        return services;
    }

    /// <summary>Readiness check: the database must be reachable through <see cref="AppDbContext"/>.</summary>
    public static IServiceCollection AddHookRelayHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks().AddDbContextCheck<AppDbContext>();
        return services;
    }

    /// <summary>
    /// Hangfire on the same SQL Server database (schema <c>hangfire</c>). The Web host passes
    /// <paramref name="runServer"/> false (dashboard and storage only); the Worker passes true and processes jobs.
    /// </summary>
    public static IServiceCollection AddHookRelayHangfire(
        this IServiceCollection services, IConfiguration configuration, bool runServer)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");

        services.AddHangfire(c => c
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            // Microsoft.Data.SqlClient through the connection factory; System.Data.SqlClient is deprecated.
            .UseSqlServerStorage(() => new SqlConnection(connectionString), new SqlServerStorageOptions
            {
                SchemaName = "hangfire",
                PrepareSchemaIfNecessary = true
            }));
        if (runServer) services.AddHangfireServer();
        return services;
    }

    private static DeliveryOptions Delivery(IServiceProvider sp) => sp.GetRequiredService<IOptions<DeliveryOptions>>().Value;
}
