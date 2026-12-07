using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Core.Exceptions;
using HookRelay.Core.Services;
using HookRelay.Infrastructure.Data;
using HookRelay.Infrastructure.Repositories;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class EventQueryTests(SqlServerFixture sql)
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebhookEndpoint Endpoint(string name) => new()
    {
        Name = name, Token = "tok-" + name, TargetUrl = "https://target.test/" + name, CreatedAt = Now.AddDays(-7)
    };

    private static WebhookEvent Event(
        WebhookEndpoint ep, EventStatus status, DateTime receivedAt, string path = "") => new()
    {
        Endpoint = ep, ReceivedAt = receivedAt, Method = "POST", Path = path, QueryString = "a=1",
        Headers = [new("X-Tag", "one"), new("X-Tag", "two")], Body = [0x1f, 0x8b, 0x00, 0xff],
        ContentType = "application/gzip", SourceIp = "10.0.0.1", Status = status, NextAttemptAt = receivedAt,
        NextTrigger = AttemptTrigger.Automatic
    };

    private static async Task Seed(TestDatabase db, params object[] entities)
    {
        await using var ctx = db.NewContext();
        ctx.AddRange(entities);
        await ctx.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Page_filters_by_status_and_endpoint_newest_first_with_totals()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var a = Endpoint("a");
        var b = Endpoint("b");
        var a1 = Event(a, EventStatus.Failed, Now.AddMinutes(-30), "/1");
        var a2 = Event(a, EventStatus.Failed, Now.AddMinutes(-10), "/2");
        var a3 = Event(a, EventStatus.Delivered, Now.AddMinutes(-20), "/3");
        var b1 = Event(b, EventStatus.Failed, Now.AddMinutes(-5), "/4");
        a2.LastError = "HTTP 500";
        await Seed(db, a1, a2, a3, b1);

        await using var ctx = db.NewContext();
        var repo = new EventRepository(ctx);

        var all = await repo.GetPageAsync(new EventFilter(null, null), Ct);
        Assert.Equal(4, all.TotalCount);
        Assert.Equal(["/4", "/2", "/3", "/1"], all.Items.Select(i => i.Path));

        var failed = await repo.GetPageAsync(new EventFilter(EventStatus.Failed, null), Ct);
        Assert.Equal(3, failed.TotalCount);
        Assert.Equal(["/4", "/2", "/1"], failed.Items.Select(i => i.Path));

        var failedA = await repo.GetPageAsync(new EventFilter(EventStatus.Failed, a.Id), Ct);
        Assert.Equal(2, failedA.TotalCount);
        Assert.Equal(["/2", "/1"], failedA.Items.Select(i => i.Path));
        var top = failedA.Items[0];
        Assert.Equal(new EventListItemDto(
            a2.Id, a.Id, "a", Now.AddMinutes(-10), "POST", "/2", EventStatus.Failed, 0, Now.AddMinutes(-10), "HTTP 500"), top);

        Assert.Empty(ctx.ChangeTracker.Entries());   // reads are untracked
    }

    [Fact]
    public async Task Page_slices_and_reports_total_independent_of_page_size()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        await Seed(db, Enumerable.Range(0, 7)
            .Select(i => (object)Event(ep, EventStatus.Pending, Now.AddMinutes(-i), "/" + i)).ToArray());

        await using var ctx = db.NewContext();
        var repo = new EventRepository(ctx);

        var p1 = await repo.GetPageAsync(new EventFilter(null, null, 1, 3), Ct);
        var p3 = await repo.GetPageAsync(new EventFilter(null, null, 3, 3), Ct);
        var p9 = await repo.GetPageAsync(new EventFilter(null, null, 9, 3), Ct);

        Assert.Equal(["/0", "/1", "/2"], p1.Items.Select(i => i.Path));
        Assert.Equal(["/6"], p3.Items.Select(i => i.Path));
        Assert.Empty(p9.Items);
        Assert.All(new[] { p1, p3, p9 }, p => Assert.Equal(7, p.TotalCount));
        Assert.Equal((3, 3), (p3.Page, p3.PageSize));
    }

    [Fact]
    public async Task Detail_returns_binary_body_headers_and_attempts_newest_first()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        var evt = Event(ep, EventStatus.Failed, Now.AddMinutes(-10), "/x");
        for (var n = 1; n <= 3; n++)
            evt.Attempts.Add(new DeliveryAttempt
            {
                AttemptNumber = n, Trigger = AttemptTrigger.Automatic, StartedAt = Now.AddMinutes(-n),
                DurationMs = 10 * n, Outcome = AttemptOutcome.HttpError, StatusCode = 500,
                ResponseHeaders = [new("Set-Cookie", "a"), new("Set-Cookie", "b")], ResponseBody = "err" + n
            });
        await Seed(db, evt);

        await using var ctx = db.NewContext();
        var repo = new EventRepository(ctx);

        var detail = await repo.GetDetailAsync(evt.Id, Ct);

        Assert.NotNull(detail);
        Assert.Equal("a", detail.EndpointName);
        Assert.False(detail.EndpointArchived);
        Assert.Equal("https://target.test/a", detail.TargetUrl);
        Assert.Equal([0x1f, 0x8b, 0x00, 0xff], detail.Body);
        Assert.Equal([new HeaderEntry("X-Tag", "one"), new HeaderEntry("X-Tag", "two")], detail.Headers);
        Assert.Equal([3, 2, 1], detail.Attempts.Select(a => a.AttemptNumber));
        Assert.Equal([new HeaderEntry("Set-Cookie", "a"), new HeaderEntry("Set-Cookie", "b")], detail.Attempts[0].ResponseHeaders);
        Assert.Equal("err3", detail.Attempts[0].ResponseBody);
        Assert.Empty(ctx.ChangeTracker.Entries());
        Assert.Null(await repo.GetDetailAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Stats_count_statuses_and_compute_the_24h_success_rate()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("a");
        var since = Now.AddHours(-24);
        await Seed(db,
            Event(ep, EventStatus.Delivered, Now.AddHours(-1)),
            Event(ep, EventStatus.Delivered, Now.AddHours(-2)),
            Event(ep, EventStatus.Delivered, Now.AddHours(-3)),
            Event(ep, EventStatus.Failed, Now.AddHours(-4)),
            Event(ep, EventStatus.Pending, Now.AddHours(-5)),
            Event(ep, EventStatus.Delivered, Now.AddHours(-30)),   // outside the window
            Event(ep, EventStatus.Failed, Now.AddHours(-48)));     // outside the window

        await using var ctx = db.NewContext();
        var stats = await new EventRepository(ctx).GetStatsAsync(since, Ct);

        Assert.Equal(4, stats.CountsByStatus[EventStatus.Delivered]);
        Assert.Equal(2, stats.CountsByStatus[EventStatus.Failed]);
        Assert.Equal(1, stats.CountsByStatus[EventStatus.Pending]);
        Assert.Equal(0, stats.CountsByStatus[EventStatus.Retrying]);
        Assert.Equal(0, stats.CountsByStatus[EventStatus.Delivering]);
        Assert.Equal(5, stats.Received24h);
        Assert.Equal(3, stats.Delivered24h);
        Assert.Equal(1, stats.Failed24h);
        Assert.Equal(0.75, stats.SuccessRate24h);
    }

    [Fact]
    public async Task Stats_rate_is_null_without_finished_events_in_the_window()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await Seed(db, Event(Endpoint("a"), EventStatus.Pending, Now.AddHours(-1)));

        await using var ctx = db.NewContext();
        var stats = await new EventRepository(ctx).GetStatsAsync(Now.AddHours(-24), Ct);

        Assert.Null(stats.SuccessRate24h);
        Assert.Equal(1, stats.Received24h);
    }

    [Fact]
    public async Task RequeueFailed_resets_only_that_endpoints_failed_events_and_never_a_delivering_row()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var a = Endpoint("a");
        var b = Endpoint("b");
        WebhookEvent Failed(WebhookEndpoint ep) => Event(ep, EventStatus.Failed, Now.AddHours(-1));
        var failed1 = Failed(a);
        var failed2 = Failed(a);
        foreach (var f in new[] { failed1, failed2 })
        {
            f.AttemptCount = 8; f.CycleAttemptCount = 8; f.LastError = "boom"; f.NextAttemptAt = Now.AddDays(1);
            f.DeliveredAt = Now.AddDays(-1); f.NextTrigger = AttemptTrigger.Automatic;
            f.LockedBy = "stale-worker"; f.LockedUntil = Now.AddMinutes(-5);
        }
        var delivering = Event(a, EventStatus.Delivering, Now.AddHours(-1));
        delivering.LockedBy = "live-worker"; delivering.LockedUntil = Now.AddMinutes(1);
        var delivered = Event(a, EventStatus.Delivered, Now.AddHours(-1));
        var retrying = Event(a, EventStatus.Retrying, Now.AddHours(-1));
        var otherFailed = Failed(b);
        await Seed(db, failed1, failed2, delivering, delivered, retrying, otherFailed);

        int count;
        await using (var ctx = db.NewContext())
            count = await new EventRepository(ctx).RequeueFailedAsync(a.Id, Now, Ct);

        Assert.Equal(2, count);
        await using var read = db.NewContext();
        var rows = await read.Events.AsNoTracking().ToDictionaryAsync(e => e.Id, Ct);
        foreach (var id in new[] { failed1.Id, failed2.Id })
        {
            var r = rows[id];
            Assert.Equal(EventStatus.Pending, r.Status);
            Assert.Equal(0, r.CycleAttemptCount);
            Assert.Equal(8, r.AttemptCount);
            Assert.Equal(Now, r.NextAttemptAt);
            Assert.Equal(AttemptTrigger.Replay, r.NextTrigger);
            Assert.Null(r.DeliveredAt);
            Assert.Null(r.LastError);
            Assert.Null(r.LockedBy);
            Assert.Null(r.LockedUntil);
        }
        Assert.Equal(EventStatus.Delivering, rows[delivering.Id].Status);
        Assert.Equal("live-worker", rows[delivering.Id].LockedBy);
        Assert.Equal(EventStatus.Delivered, rows[delivered.Id].Status);
        Assert.Equal(EventStatus.Retrying, rows[retrying.Id].Status);
        Assert.Equal(EventStatus.Failed, rows[otherFailed.Id].Status);
    }

    [Fact]
    public async Task Detail_carries_the_archived_flag_of_its_endpoint()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ep = Endpoint("old");
        ep.ArchivedAt = Now;
        var evt = Event(ep, EventStatus.Failed, Now);
        await Seed(db, evt);

        await using var ctx = db.NewContext();
        var detail = await new EventRepository(ctx).GetDetailAsync(evt.Id, Ct);

        Assert.True(detail!.EndpointArchived);
    }

    [Fact]
    public async Task Endpoint_queries_list_counts_and_non_final_check()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var busy = Endpoint("busy");
        var idle = Endpoint("idle");
        await Seed(db,
            Event(busy, EventStatus.Retrying, Now), Event(busy, EventStatus.Failed, Now), Event(busy, EventStatus.Failed, Now),
            Event(idle, EventStatus.Delivered, Now), Event(idle, EventStatus.Failed, Now));

        await using var ctx = db.NewContext();
        var repo = new EndpointRepository(ctx);

        Assert.Equal(2, (await repo.ListAsync(Ct)).Count);
        var names = await repo.ListNamesAsync(Ct);
        Assert.Equal(["busy", "idle"], names.Select(n => n.Name).Order());
        Assert.All(names, n => Assert.False(n.IsArchived));
        Assert.Empty(ctx.ChangeTracker.Entries());
        var counts = await repo.GetStatusCountsAsync(busy.Id, Ct);
        Assert.Equal((1, 2, 0), (counts[EventStatus.Retrying], counts[EventStatus.Failed], counts[EventStatus.Delivered]));
        var total = await repo.GetStatusCountsAsync(null, Ct);
        Assert.Equal(3, total[EventStatus.Failed]);
        Assert.True(await repo.HasNonFinalEventsAsync(busy.Id, Ct));
        Assert.False(await repo.HasNonFinalEventsAsync(idle.Id, Ct));
    }

    [Fact]
    public async Task Replay_through_the_real_stack_resets_the_event()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var evt = Event(Endpoint("a"), EventStatus.Failed, Now.AddHours(-1));
        evt.CycleAttemptCount = 8; evt.LastError = "boom"; evt.LockedBy = "w"; evt.LockedUntil = Now;
        await Seed(db, evt);

        await using (var ctx = db.NewContext())
            await Service(ctx).ReplayAsync(evt.Id, Ct);

        await using var read = db.NewContext();
        var row = await read.Events.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(EventStatus.Pending, row.Status);
        Assert.Equal(AttemptTrigger.Replay, row.NextTrigger);
        Assert.Equal(Now, row.NextAttemptAt);
        Assert.Null(row.LastError);
        Assert.Null(row.LockedBy);
    }

    [Fact]
    public async Task Replay_while_the_row_changed_concurrently_throws_ConcurrencyException()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var evt = Event(Endpoint("a"), EventStatus.Failed, Now.AddHours(-1));
        await Seed(db, evt);

        await using var ctx = db.NewContext();
        var repo = new EventRepository(ctx);
        var loaded = await repo.GetByIdAsync(evt.Id, Ct);          // tracked, holds the original row version
        Assert.NotNull(loaded);

        await using (var other = db.NewContext())                   // someone else changes the row meanwhile
            await other.Events.Where(e => e.Id == evt.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.LastError, "changed elsewhere"), Ct);

        var service = new EventService(repo, new EndpointRepository(ctx), new UnitOfWork(ctx),
            new FakeTimeProvider(new DateTimeOffset(Now)));
        await Assert.ThrowsAsync<ConcurrencyException>(() => service.ReplayAsync(evt.Id, Ct));

        await using var read = db.NewContext();
        var row = await read.Events.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(EventStatus.Failed, row.Status);               // the stale replay did not win
        Assert.Equal("changed elsewhere", row.LastError);
    }

    private static EventService Service(AppDbContext ctx) =>
        new(new EventRepository(ctx), new EndpointRepository(ctx), new UnitOfWork(ctx),
            new FakeTimeProvider(new DateTimeOffset(Now)));
}
