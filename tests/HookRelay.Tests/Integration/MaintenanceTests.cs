using Hangfire;
using Hangfire.Storage;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Services;
using HookRelay.Infrastructure;
using HookRelay.Infrastructure.Repositories;
using HookRelay.Tests.Integration.Infrastructure;
using HookRelay.Worker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class MaintenanceTests(SqlServerFixture sql)
{
    private static readonly DateTime Now = new(2026, 11, 26, 12, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MaintenanceService ServiceFor(EventRepository repo) =>
        new(repo, new FakeTimeProvider(new DateTimeOffset(Now)), new RetentionSettings(30));

    private static async Task<Guid> SeedAsync(
        TestDatabase db, EventStatus status, DateTime? lockedUntil = null, DateTime? deliveredAt = null, int attempts = 0)
    {
        await using var ctx = db.NewContext();
        var endpoint = await ctx.Endpoints.FirstOrDefaultAsync(Ct);
        if (endpoint is null)
        {
            endpoint = new WebhookEndpoint { Name = "m", Token = "tok-m", TargetUrl = "https://t.example", CreatedAt = Now };
            ctx.Add(endpoint);
            await ctx.SaveChangesAsync(Ct);
        }
        var evt = new WebhookEvent
        {
            EndpointId = endpoint.Id, ReceivedAt = Now.AddDays(-400), Method = "POST", Status = status,
            NextAttemptAt = Now.AddDays(-400), LockedBy = lockedUntil is null ? null : "worker-x", LockedUntil = lockedUntil,
            DeliveredAt = deliveredAt, AttemptCount = attempts
        };
        for (var i = 1; i <= attempts; i++)
            evt.Attempts.Add(new DeliveryAttempt
            {
                AttemptNumber = i, Trigger = AttemptTrigger.Automatic, StartedAt = Now.AddDays(-400), Outcome = AttemptOutcome.Success
            });
        ctx.Add(evt);
        await ctx.SaveChangesAsync(Ct);
        return evt.Id;
    }

    [Fact]
    public async Task Recover_resets_only_expired_leases()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var expired = await SeedAsync(db, EventStatus.Delivering, lockedUntil: Now.AddSeconds(-1));
        var live = await SeedAsync(db, EventStatus.Delivering, lockedUntil: Now.AddSeconds(30));
        var pending = await SeedAsync(db, EventStatus.Pending);
        await using var ctx = db.NewContext();

        var recovered = await ServiceFor(new EventRepository(ctx)).RecoverStuckAsync(Ct);

        Assert.Equal(1, recovered);
        await using var verify = db.NewContext();
        var e = await verify.Events.AsNoTracking().SingleAsync(x => x.Id == expired, Ct);
        Assert.Equal(EventStatus.Retrying, e.Status);
        Assert.Equal(Now, e.NextAttemptAt);
        Assert.Null(e.LockedBy);
        Assert.Null(e.LockedUntil);
        var l = await verify.Events.AsNoTracking().SingleAsync(x => x.Id == live, Ct);
        Assert.Equal(EventStatus.Delivering, l.Status);
        Assert.Equal("worker-x", l.LockedBy);
        Assert.Equal(Now.AddSeconds(30), l.LockedUntil);
        Assert.Equal(EventStatus.Pending, (await verify.Events.AsNoTracking().SingleAsync(x => x.Id == pending, Ct)).Status);
    }

    [Fact]
    public async Task Retention_deletes_old_delivered_only()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var old = await SeedAsync(db, EventStatus.Delivered, deliveredAt: Now.AddDays(-31), attempts: 2);
        var recent = await SeedAsync(db, EventStatus.Delivered, deliveredAt: Now.AddDays(-29), attempts: 1);
        var failed = await SeedAsync(db, EventStatus.Failed, attempts: 1);
        var retrying = await SeedAsync(db, EventStatus.Retrying, attempts: 1);
        await using var ctx = db.NewContext();

        var deleted = await ServiceFor(new EventRepository(ctx)).ApplyRetentionAsync(Ct);

        Assert.Equal(1, deleted);
        await using var verify = db.NewContext();
        Assert.Equivalent(new[] { recent, failed, retrying }, await verify.Events.Select(e => e.Id).ToListAsync(Ct));
        Assert.False(await verify.Attempts.AnyAsync(a => a.EventId == old, Ct));
        Assert.Equal(3, await verify.Attempts.CountAsync(Ct));
    }

    [Fact]
    public async Task Worker_registers_both_recurring_jobs_at_startup()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = db.ConnectionString
        });
        // Same composition as Worker/Program.cs.
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddHookRelayHangfire(builder.Configuration, runServer: true);
        builder.Services.AddHostedService<RecurringJobsRegistrar>();
        using var host = builder.Build();

        await host.StartAsync(Ct);
        try
        {
            using var connection = host.Services.GetRequiredService<Hangfire.JobStorage>().GetConnection();
            var jobs = connection.GetRecurringJobs().ToDictionary(j => j.Id);
            Assert.Equal(Cron.Minutely(), jobs["recover-stuck-events"].Cron);
            Assert.Equal(Cron.Daily(), jobs["retention"].Cron);
            Assert.Equal(2, jobs.Count);
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }
}
