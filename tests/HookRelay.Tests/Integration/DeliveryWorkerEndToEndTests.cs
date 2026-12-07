using System.Text;
using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Interfaces.Services;
using HookRelay.Core.Services;
using HookRelay.Infrastructure;
using HookRelay.Tests.Fakes;
using HookRelay.Tests.Helpers;
using HookRelay.Tests.Integration.Infrastructure;
using HookRelay.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class DeliveryWorkerEndToEndTests : IClassFixture<StubReceiver>
{
    private const string Token = "tok-worker";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    private readonly SqlServerFixture _sql;
    private readonly StubReceiver _stub;

    public DeliveryWorkerEndToEndTests(SqlServerFixture sql, StubReceiver stub)
    {
        _sql = sql;
        _stub = stub;
        _stub.Reset();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retries_until_receiver_recovers_then_delivers()
    {
        await using var db = await TestDatabase.CreateAsync(_sql);
        await SeedEndpointAsync(db);
        var calls = 0;
        _stub.Respond = (_, ctx) =>
        {
            ctx.Response.StatusCode = Interlocked.Increment(ref calls) <= 2 ? 503 : 200;
            return Task.CompletedTask;
        };
        using var host = BuildHost(db);
        await host.StartAsync(Ct);

        var eventId = await IngestAsync(host);
        await Poll.UntilAsync(() => StatusIsAsync(db, eventId, EventStatus.Delivered), Deadline, "the event is delivered");
        await host.StopAsync(Ct);

        await using var ctx = db.NewContext();
        var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
        Assert.Equal(3, evt.AttemptCount);
        Assert.NotNull(evt.DeliveredAt);
        Assert.Null(evt.LockedBy);
        var attempts = await ctx.Attempts.Where(a => a.EventId == eventId).OrderBy(a => a.AttemptNumber).ToListAsync(Ct);
        Assert.Equal([1, 2, 3], attempts.Select(a => a.AttemptNumber));
        Assert.Equal(
            [AttemptOutcome.HttpError, AttemptOutcome.HttpError, AttemptOutcome.Success],
            attempts.Select(a => a.Outcome));
        Assert.Equal([503, 503, 200], attempts.Select(a => a.StatusCode));
        Assert.Equal(3, _stub.Received.Count);
    }

    [Fact]
    public async Task Two_workers_deliver_each_event_exactly_once_when_receiver_is_healthy()
    {
        const int eventCount = 50;
        await using var db = await TestDatabase.CreateAsync(_sql);
        await SeedEndpointAsync(db);
        _stub.Respond = async (_, ctx) =>
        {
            await Task.Delay(20, ctx.RequestAborted);    // keeps both workers busy at the same time
            ctx.Response.StatusCode = 200;
        };
        var smallBatches = new Dictionary<string, string?> { ["Delivery:BatchSize"] = "5" };
        CountingDeliveryService.Counter first = new(), second = new();
        using var host1 = BuildHost(db, smallBatches, Counting(first));
        using var host2 = BuildHost(db, smallBatches, Counting(second));

        var ids = new List<Guid>();
        for (var i = 0; i < eventCount; i++) ids.Add(await IngestAsync(host1));
        await Task.WhenAll(host1.StartAsync(Ct), host2.StartAsync(Ct));
        await Poll.UntilAsync(
            async () =>
            {
                await using var ctx = db.NewContext();
                return await ctx.Events.CountAsync(e => e.Status == EventStatus.Delivered, Ct) == eventCount;
            },
            Deadline, "every event is delivered");
        await Task.WhenAll(host1.StopAsync(Ct), host2.StopAsync(Ct));

        var deliveries = _stub.Received
            .GroupBy(r => Guid.Parse(Assert.Single(r.HeaderValues("X-HookRelay-Event-Id"))))
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(ids.Order(), deliveries.Keys.Order());
        Assert.All(deliveries.Values, count => Assert.Equal(1, count));
        await using (var ctx = db.NewContext())
            Assert.Equal(eventCount, await ctx.Attempts.CountAsync(Ct));
        TestContext.Current.TestOutputHelper?.WriteLine($"Deliveries per worker: {first.Processed}, {second.Processed}");
        Assert.Equal(eventCount, first.Processed + second.Processed);
        // Both workers took part, otherwise the test proves nothing about two workers.
        Assert.True(first.Processed > 0 && second.Processed > 0);
    }

    [Fact]
    public async Task Stopping_mid_flight_releases_the_event()
    {
        await using var db = await TestDatabase.CreateAsync(_sql);
        await SeedEndpointAsync(db);
        _stub.Respond = async (_, ctx) =>
        {
            try { await Task.Delay(Timeout.Infinite, ctx.RequestAborted); }
            catch (OperationCanceledException) { }
        };
        var longHttpTimeout = new Dictionary<string, string?> { ["Delivery:TimeoutSeconds"] = "60" };
        using var host = BuildHost(db, longHttpTimeout,
            s => s.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMilliseconds(500)));
        await host.StartAsync(Ct);

        var eventId = await IngestAsync(host);
        await Poll.UntilAsync(() => _stub.Received.Count == 1, Deadline, "the delivery is in flight");
        await host.StopAsync(Ct);

        await using var ctx = db.NewContext();
        var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
        Assert.Equal(EventStatus.Retrying, evt.Status);
        Assert.Null(evt.LockedBy);
        Assert.Null(evt.LockedUntil);
        Assert.Equal(0, evt.AttemptCount);
        Assert.False(await ctx.Attempts.AnyAsync(a => a.EventId == eventId, Ct));
    }

    [Fact]
    public async Task Unexpected_failure_releases_the_event_for_thirty_seconds_and_the_worker_keeps_running()
    {
        await using var db = await TestDatabase.CreateAsync(_sql);
        await SeedEndpointAsync(db);
        Guid? poisoned = null;
        using var host = BuildHost(db, services: s => s.AddScoped<IDeliveryService>(sp => new ThrowingDeliveryService(
            ActivatorUtilities.CreateInstance<DeliveryService>(sp), id => id == poisoned)));
        poisoned = await IngestAsync(host);
        var healthy = await IngestAsync(host);

        var before = TimeProvider.System.GetUtcNow().UtcDateTime;
        await host.StartAsync(Ct);
        await Poll.UntilAsync(
            async () =>
            {
                await using var ctx = db.NewContext();
                return await ctx.Events.AnyAsync(e => e.Id == poisoned && e.Status == EventStatus.Retrying, Ct);
            },
            Deadline, "the failing event is released");
        var after = TimeProvider.System.GetUtcNow().UtcDateTime;
        var later = await IngestAsync(host);
        await Poll.UntilAsync(
            async () => await StatusIsAsync(db, healthy, EventStatus.Delivered) && await StatusIsAsync(db, later, EventStatus.Delivered),
            Deadline, "the other events are delivered");
        await host.StopAsync(Ct);

        await using var verify = db.NewContext();
        var evt = await verify.Events.SingleAsync(e => e.Id == poisoned, Ct);
        Assert.Equal(EventStatus.Retrying, evt.Status);
        Assert.Null(evt.LockedBy);
        Assert.Null(evt.LockedUntil);
        Assert.Equal(0, evt.AttemptCount);
        Assert.InRange(evt.NextAttemptAt, before.AddSeconds(30), after.AddSeconds(30));
        Assert.False(await verify.Attempts.AnyAsync(a => a.EventId == poisoned, Ct));
        Assert.Equal(2, _stub.Received.Count);    // only the healthy events were sent: no hot loop
    }

    private IHost BuildHost(
        TestDatabase db, Dictionary<string, string?>? settings = null, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Testing" });
        var config = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = db.ConnectionString,
            ["Delivery:BaseDelaySeconds"] = "0.1",
            ["Delivery:MaxDelaySeconds"] = "0.2",
            ["Delivery:MaxAttemptsPerCycle"] = "6",
            ["Worker:PollIntervalMs"] = "50"
        };
        foreach (var (key, value) in settings ?? []) config[key] = value;
        builder.Configuration.AddInMemoryCollection(config);
        builder.ConfigureContainer(new DefaultServiceProviderFactory(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));

        // Same composition as Worker/Program.cs.
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.Configure<DeliveryWorkerOptions>(builder.Configuration.GetSection(DeliveryWorkerOptions.SectionName));
        builder.Services.AddHostedService<DeliveryWorker>();
        services?.Invoke(builder.Services);
        return builder.Build();
    }

    private static Action<IServiceCollection> Counting(CountingDeliveryService.Counter counter) =>
        s => s.AddScoped<IDeliveryService>(sp =>
            new CountingDeliveryService(ActivatorUtilities.CreateInstance<DeliveryService>(sp), counter));

    private async Task SeedEndpointAsync(TestDatabase db)
    {
        await using var ctx = db.NewContext();
        ctx.Add(new WebhookEndpoint
        {
            Name = "worker", Token = Token, TargetUrl = new Uri(_stub.BaseAddress, "/hook").ToString(),
            CreatedAt = new DateTime(2026, 11, 26, 9, 0, 0, DateTimeKind.Utc)
        });
        await ctx.SaveChangesAsync(Ct);
    }

    private static async Task<Guid> IngestAsync(IHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IIngestService>().IngestAsync(
            new IncomingWebhook(Token, "POST", "", "", [new HeaderEntry("Content-Type", "application/json")],
                Encoding.UTF8.GetBytes("""{"order":1}"""), "application/json", "127.0.0.1"),
            Ct);
    }

    private static async Task<bool> StatusIsAsync(TestDatabase db, Guid eventId, EventStatus status)
    {
        await using var ctx = db.NewContext();
        return await ctx.Events.AnyAsync(e => e.Id == eventId && e.Status == status, Ct);
    }
}
