using HookRelay.Core.Dtos;
using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Infrastructure.Repositories;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class EventClaimTests(SqlServerFixture sql)
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Lease = Now.AddSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Claim_carries_is_test()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        Guid testId, realId;
        await using (var ctx = db.NewContext())
        {
            var ep = Endpoint("active");
            var test = Event(ep, EventStatus.Pending, Now.AddMinutes(-1));
            test.IsTest = true;
            var real = Event(ep, EventStatus.Pending, Now.AddMinutes(-1));
            ctx.AddRange(test, real);
            await ctx.SaveChangesAsync(Ct);
            (testId, realId) = (test.Id, real.Id);
        }

        IReadOnlyList<ClaimedEvent> claimed;
        await using (var ctx = db.NewContext())
            claimed = await new EventRepository(ctx).ClaimDueAsync("w1", 10, Now, Lease, Ct);

        Assert.True(claimed.Single(c => c.Id == testId).IsTest);
        Assert.False(claimed.Single(c => c.Id == realId).IsTest);
    }

    [Fact]
    public async Task Claims_only_due_pending_or_retrying_events_of_active_endpoints()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        Guid duePending, dueRetrying;
        await using (var ctx = db.NewContext())
        {
            var active = Endpoint("active");
            var paused = Endpoint("paused", isPaused: true);
            var archived = Endpoint("archived", archivedAt: Now.AddDays(-1));
            var a = Event(active, EventStatus.Pending, Now.AddMinutes(-2));
            a.Path = "/orders/1";
            a.QueryString = "a=1";
            a.Headers = [new("X-Tag", "one"), new("X-Tag", "two")];
            a.Body = [0x1f, 0x8b, 0x00, 0xff];
            a.ContentType = "application/octet-stream";
            a.AttemptCount = 3;
            a.CycleAttemptCount = 1;
            a.NextTrigger = AttemptTrigger.Replay;
            var b = Event(active, EventStatus.Retrying, Now);                       // due exactly now
            ctx.AddRange(
                a, b,
                Event(active, EventStatus.Retrying, Now.AddSeconds(1)),            // not yet due
                Event(active, EventStatus.Delivered, Now.AddMinutes(-5)),
                Event(active, EventStatus.Failed, Now.AddMinutes(-5)),
                Event(active, EventStatus.Delivering, Now.AddMinutes(-5)),         // already claimed
                Event(paused, EventStatus.Pending, Now.AddMinutes(-5)),
                Event(archived, EventStatus.Pending, Now.AddMinutes(-5)));
            await ctx.SaveChangesAsync(Ct);
            (duePending, dueRetrying) = (a.Id, b.Id);
        }

        IReadOnlyList<ClaimedEvent> claimed;
        await using (var ctx = db.NewContext())
            claimed = await new EventRepository(ctx).ClaimDueAsync("w1", 10, Now, Lease, Ct);

        Assert.Equal([duePending, dueRetrying], claimed.Select(c => c.Id));
        var first = claimed[0];
        Assert.Equal("https://target.test/active", first.TargetUrl);
        Assert.Equal("POST", first.Method);
        Assert.Equal("/orders/1", first.Path);
        Assert.Equal("a=1", first.QueryString);
        Assert.Equal([new HeaderEntry("X-Tag", "one"), new HeaderEntry("X-Tag", "two")], first.Headers);
        Assert.Equal(new byte[] { 0x1f, 0x8b, 0x00, 0xff }, first.Body);
        Assert.Equal("application/octet-stream", first.ContentType);
        Assert.Equal(3, first.AttemptCount);
        Assert.Equal(1, first.CycleAttemptCount);
        Assert.Equal(AttemptTrigger.Replay, first.NextTrigger);

        await using (var ctx = db.NewContext())
        {
            var rows = await ctx.Events.Where(e => e.Id == duePending || e.Id == dueRetrying).ToListAsync(Ct);
            Assert.All(rows, e =>
            {
                Assert.Equal(EventStatus.Delivering, e.Status);
                Assert.Equal("w1", e.LockedBy);
                Assert.Equal(Lease, e.LockedUntil);
            });
            Assert.Equal(1, await ctx.Events.CountAsync(e => e.Status == EventStatus.Delivering && e.LockedBy == null, Ct));
        }
    }

    [Fact]
    public async Task Respects_batch_size_and_orders_by_NextAttemptAt()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var byDueTime = new List<Guid>();
        await using (var ctx = db.NewContext())
        {
            var ep = Endpoint("e");
            // Inserted out of order; minutes ago: 1, 5, 3, 4, 2 (Pending and Retrying mixed).
            var events = new[] { 1, 5, 3, 4, 2 }
                .Select(m => Event(ep, m % 2 == 0 ? EventStatus.Retrying : EventStatus.Pending, Now.AddMinutes(-m)))
                .ToList();
            ctx.AddRange(events);
            await ctx.SaveChangesAsync(Ct);
            byDueTime.AddRange(events.OrderBy(e => e.NextAttemptAt).Select(e => e.Id));
        }

        await using (var ctx = db.NewContext())
        {
            var repo = new EventRepository(ctx);
            var firstBatch = await repo.ClaimDueAsync("w1", 3, Now, Lease, Ct);
            Assert.Equal(byDueTime.Take(3), firstBatch.Select(c => c.Id));

            var secondBatch = await repo.ClaimDueAsync("w1", 3, Now, Lease, Ct);
            Assert.Equal(byDueTime.Skip(3), secondBatch.Select(c => c.Id));

            Assert.Empty(await repo.ClaimDueAsync("w1", 3, Now, Lease, Ct));
        }
    }

    [Fact]
    public async Task Concurrent_workers_never_claim_the_same_event()
    {
        const int eventCount = 200, workerCount = 8, batchSize = 10;
        await using var db = await TestDatabase.CreateAsync(sql);
        await using (var ctx = db.NewContext())
        {
            var ep = Endpoint("e");
            ctx.AddRange(Enumerable.Range(0, eventCount)
                .Select(i => Event(ep, i % 2 == 0 ? EventStatus.Pending : EventStatus.Retrying, Now.AddMilliseconds(-i))));
            await ctx.SaveChangesAsync(Ct);
        }

        using var start = new Barrier(workerCount);
        var workers = Enumerable.Range(1, workerCount).Select(n => Task.Run(async () =>
        {
            var workerId = $"w{n}";
            var mine = new List<Guid>();
            await using var ctx = db.NewContext();                 // own context => own connection
            var repo = new EventRepository(ctx);
            await ctx.Database.OpenConnectionAsync(Ct);            // connect before the race starts
            start.SignalAndWait(Ct);
            while (true)
            {
                var batch = await repo.ClaimDueAsync(workerId, batchSize, Now, Lease, Ct);
                if (batch.Count == 0) break;
                Assert.True(batch.Count <= batchSize);
                mine.AddRange(batch.Select(c => c.Id));
            }
            return (WorkerId: workerId, Ids: mine);
        }, Ct)).ToList();

        var results = await Task.WhenAll(workers);
        TestContext.Current.TestOutputHelper?.WriteLine(
            "Claims per worker: " + string.Join(", ", results.Select(r => $"{r.WorkerId}={r.Ids.Count}")));

        var all = results.SelectMany(r => r.Ids).ToList();
        Assert.Equal(eventCount, all.Count);
        Assert.Equal(eventCount, all.Distinct().Count());

        await using (var ctx = db.NewContext())
        {
            var owners = await ctx.Events.ToDictionaryAsync(e => e.Id, e => (e.Status, e.LockedBy), Ct);
            Assert.Equal(eventCount, owners.Count);
            foreach (var (workerId, ids) in results)
                foreach (var id in ids)
                    Assert.Equal((EventStatus.Delivering, workerId), owners[id]);
        }
        // More than one worker took part, otherwise the test proves nothing about concurrency.
        Assert.True(results.Count(r => r.Ids.Count > 0) > 1);
    }

    [Fact]
    public async Task Claim_skips_rows_held_by_an_open_claim_without_blocking_or_over_locking()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using (var ctx = db.NewContext())
        {
            var ep = Endpoint("e");
            ctx.AddRange(Enumerable.Range(0, 200).Select(i => Event(ep, EventStatus.Pending, Now.AddSeconds(-i))));
            await ctx.SaveChangesAsync(Ct);
        }

        await using var ctx1 = db.NewContext();
        await using var tx1 = await ctx1.Database.BeginTransactionAsync(Ct);    // w1's claim stays uncommitted
        var first = await new EventRepository(ctx1).ClaimDueAsync("w1", 10, Now, Lease, Ct);

        await using var ctx2 = db.NewContext();
        ctx2.Database.SetCommandTimeout(TimeSpan.FromSeconds(5));             // blocking would time out
        var second = await new EventRepository(ctx2).ClaimDueAsync("w2", 10, Now, Lease, Ct);

        Assert.Equal(10, first.Count);
        Assert.Equal(10, second.Count);                                        // only w1's 10 rows are skipped
        Assert.Empty(first.Select(c => c.Id).Intersect(second.Select(c => c.Id)));
        await tx1.RollbackAsync(Ct);
    }

    [Fact]
    public async Task Complete_truncates_a_5000_char_last_error_instead_of_failing()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var eventId = await SeedClaimedEventAsync(db, "w1", AttemptTrigger.Automatic);
        var attempt = Attempt(eventId);
        attempt.ErrorMessage = new string('e', 5000);
        var update = new EventOutcomeUpdate(EventStatus.Retrying, 1, 1, Now.AddSeconds(5), null, new string('x', 5000));

        bool updated;
        await using (var ctx = db.NewContext())
            updated = await new EventRepository(ctx).CompleteAttemptAsync(attempt, update, "w1", Ct);

        Assert.True(updated);
        await using var verify = db.NewContext();
        Assert.Equal(new string('x', 2000), (await verify.Events.SingleAsync(e => e.Id == eventId, Ct)).LastError);
        Assert.Equal(new string('e', 2000), (await verify.Attempts.SingleAsync(a => a.EventId == eventId, Ct)).ErrorMessage);
    }

    [Fact]
    public async Task Complete_updates_event_and_inserts_attempt_when_lease_owned()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var eventId = await SeedClaimedEventAsync(db, "w1", AttemptTrigger.Replay);
        var attempt = Attempt(eventId);
        var next = Now.AddSeconds(5).AddTicks(1234567);
        var update = new EventOutcomeUpdate(EventStatus.Retrying, 4, 2, next, null, "HTTP 503");

        bool updated;
        await using (var ctx = db.NewContext())
            updated = await new EventRepository(ctx).CompleteAttemptAsync(attempt, update, "w1", Ct);

        Assert.True(updated);
        Assert.NotEqual(Guid.Empty, attempt.Id);
        await using (var ctx = db.NewContext())
        {
            var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
            Assert.Equal(EventStatus.Retrying, evt.Status);
            Assert.Equal(4, evt.AttemptCount);
            Assert.Equal(2, evt.CycleAttemptCount);
            Assert.Equal(next, evt.NextAttemptAt);
            Assert.Null(evt.DeliveredAt);
            Assert.Equal("HTTP 503", evt.LastError);
            Assert.Equal(AttemptTrigger.Automatic, evt.NextTrigger);
            Assert.Null(evt.LockedBy);
            Assert.Null(evt.LockedUntil);

            var stored = await ctx.Attempts.SingleAsync(a => a.EventId == eventId, Ct);
            AssertAttemptEqual(attempt, stored);
        }
    }

    [Fact]
    public async Task Complete_marks_delivered_with_delivered_at()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var eventId = await SeedClaimedEventAsync(db, "w1", AttemptTrigger.Automatic);
        var attempt = Attempt(eventId);
        attempt.Outcome = AttemptOutcome.Success;
        attempt.StatusCode = 200;
        attempt.ErrorMessage = null;
        attempt.ScheduledNextAttemptAt = null;
        var deliveredAt = Now.AddTicks(42);

        await using (var ctx = db.NewContext())
            Assert.True(await new EventRepository(ctx).CompleteAttemptAsync(
                attempt, new EventOutcomeUpdate(EventStatus.Delivered, 1, 1, Now, deliveredAt, null), "w1", Ct));

        await using (var ctx = db.NewContext())
        {
            var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
            Assert.Equal(EventStatus.Delivered, evt.Status);
            Assert.Equal(deliveredAt, evt.DeliveredAt);
            Assert.Null(evt.LastError);
            AssertAttemptEqual(attempt, await ctx.Attempts.SingleAsync(a => a.EventId == eventId, Ct));
        }
    }

    [Fact]
    public async Task Complete_by_late_worker_inserts_attempt_but_leaves_event_untouched()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var eventId = await SeedClaimedEventAsync(db, "w1", AttemptTrigger.Automatic);
        await using (var ctx = db.NewContext())     // lease expired and was taken over by w2
            await ctx.Events.Where(e => e.Id == eventId)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.LockedBy, "w2"), Ct);

        var attempt = Attempt(eventId);
        bool updated;
        await using (var ctx = db.NewContext())
            updated = await new EventRepository(ctx).CompleteAttemptAsync(
                attempt, new EventOutcomeUpdate(EventStatus.Delivered, 1, 1, Now, Now, null), "w1", Ct);

        Assert.False(updated);
        await using (var ctx = db.NewContext())
        {
            var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
            Assert.Equal(EventStatus.Delivering, evt.Status);
            Assert.Equal("w2", evt.LockedBy);
            Assert.Equal(Lease, evt.LockedUntil);
            Assert.Equal(0, evt.AttemptCount);
            Assert.Null(evt.DeliveredAt);
            AssertAttemptEqual(attempt, await ctx.Attempts.SingleAsync(a => a.EventId == eventId, Ct));
        }
    }

    [Fact]
    public async Task Release_returns_event_to_retrying_due_at_the_given_time()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var eventId = await SeedClaimedEventAsync(db, "w1", AttemptTrigger.Replay);
        var nextAttemptAt = Now.AddSeconds(3);

        await using (var ctx = db.NewContext())
        {
            var repo = new EventRepository(ctx);
            await repo.ReleaseClaimAsync(eventId, "w2", nextAttemptAt, Ct);    // not the owner: no effect
            var untouched = await ctx.Events.AsNoTracking().SingleAsync(e => e.Id == eventId, Ct);
            Assert.Equal(EventStatus.Delivering, untouched.Status);
            Assert.Equal("w1", untouched.LockedBy);

            await repo.ReleaseClaimAsync(eventId, "w1", nextAttemptAt, Ct);
        }

        await using (var ctx = db.NewContext())
        {
            var evt = await ctx.Events.SingleAsync(e => e.Id == eventId, Ct);
            Assert.Equal(EventStatus.Retrying, evt.Status);
            Assert.Equal(nextAttemptAt, evt.NextAttemptAt);
            Assert.Null(evt.LockedBy);
            Assert.Null(evt.LockedUntil);
            Assert.Equal(AttemptTrigger.Replay, evt.NextTrigger);    // release does not consume the replay
            Assert.Equal(0, evt.AttemptCount);
        }

        await using (var ctx = db.NewContext())    // not claimable before that time, claimable from it
        {
            var repo = new EventRepository(ctx);
            Assert.Empty(await repo.ClaimDueAsync("w2", 10, nextAttemptAt.AddTicks(-1), Lease, Ct));
            Assert.Equal([eventId], (await repo.ClaimDueAsync("w2", 10, nextAttemptAt, Lease, Ct)).Select(c => c.Id));
        }
    }

    private static async Task<Guid> SeedClaimedEventAsync(TestDatabase db, string workerId, AttemptTrigger trigger)
    {
        Guid id;
        await using (var ctx = db.NewContext())
        {
            var evt = Event(Endpoint("e"), EventStatus.Pending, Now.AddMinutes(-1));
            evt.NextTrigger = trigger;
            ctx.Add(evt);
            await ctx.SaveChangesAsync(Ct);
            id = evt.Id;
        }
        await using (var ctx = db.NewContext())
            Assert.Equal([id], (await new EventRepository(ctx).ClaimDueAsync(workerId, 10, Now, Lease, Ct)).Select(c => c.Id));
        return id;
    }

    private static WebhookEndpoint Endpoint(string name, bool isPaused = false, DateTime? archivedAt = null) => new()
    {
        Name = name, Token = "tok-" + name, TargetUrl = "https://target.test/" + name,
        IsPaused = isPaused, ArchivedAt = archivedAt, CreatedAt = Now.AddDays(-7)
    };

    private static WebhookEvent Event(WebhookEndpoint endpoint, EventStatus status, DateTime nextAttemptAt) => new()
    {
        Endpoint = endpoint, ReceivedAt = Now.AddMinutes(-10), Method = "POST", Path = "", QueryString = "",
        Headers = [new("Content-Type", "application/json")], Body = "{}"u8.ToArray(), ContentType = "application/json",
        Status = status, NextAttemptAt = nextAttemptAt, NextTrigger = AttemptTrigger.Automatic
    };

    private static DeliveryAttempt Attempt(Guid eventId) => new()
    {
        EventId = eventId, AttemptNumber = 4, Trigger = AttemptTrigger.Replay,
        StartedAt = Now.AddTicks(7654321), DurationMs = 812, Outcome = AttemptOutcome.HttpError, StatusCode = 503,
        ResponseHeaders = [new("Set-Cookie", "a=1"), new("Set-Cookie", "b=2"), new("X-Quote", "say \"hi\" <b>")],
        ResponseBody = "upstream unavailable – ünïcödé", ResponseBodyTruncated = true,
        ErrorMessage = "HTTP 503", ScheduledNextAttemptAt = Now.AddSeconds(5).AddTicks(1)
    };

    private static void AssertAttemptEqual(DeliveryAttempt expected, DeliveryAttempt actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.EventId, actual.EventId);
        Assert.Equal(expected.AttemptNumber, actual.AttemptNumber);
        Assert.Equal(expected.Trigger, actual.Trigger);
        Assert.Equal(expected.StartedAt, actual.StartedAt);
        Assert.Equal(DateTimeKind.Utc, actual.StartedAt.Kind);
        Assert.Equal(expected.DurationMs, actual.DurationMs);
        Assert.Equal(expected.Outcome, actual.Outcome);
        Assert.Equal(expected.StatusCode, actual.StatusCode);
        Assert.Equal(expected.ResponseHeaders, actual.ResponseHeaders);
        Assert.Equal(expected.ResponseBody, actual.ResponseBody);
        Assert.Equal(expected.ResponseBodyTruncated, actual.ResponseBodyTruncated);
        Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
        Assert.Equal(expected.ScheduledNextAttemptAt, actual.ScheduledNextAttemptAt);
    }
}
