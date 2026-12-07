using HookRelay.Core.Entities;
using HookRelay.Core.Enums;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class PersistenceTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Event_round_trips_bytes_headers_and_utc_times_exactly()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var body = new byte[] { 0x1f, 0x8b, 0x00, 0xff, 0x7f };       // gzip-ish, invalid UTF-8
        var received = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
        Guid id;
        await using (var ctx = db.NewContext())
        {
            var ep = new WebhookEndpoint { Name = "e", Token = "tok", TargetUrl = "https://t", CreatedAt = received };
            var evt = new WebhookEvent
            {
                Endpoint = ep, ReceivedAt = received, Method = "POST", Path = "", QueryString = "",
                Headers = [new("X-Tag", "one"), new("X-Tag", "two")], Body = body, ContentType = null,
                Status = EventStatus.Pending, NextAttemptAt = received
            };
            ctx.Add(evt);
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
            id = evt.Id;
        }
        await using (var ctx = db.NewContext())
        {
            var loaded = await ctx.Events.SingleAsync(e => e.Id == id, TestContext.Current.CancellationToken);
            Assert.Equal(body, loaded.Body);
            Assert.Equal([new HeaderEntry("X-Tag", "one"), new HeaderEntry("X-Tag", "two")], loaded.Headers);
            Assert.Equal(DateTimeKind.Utc, loaded.ReceivedAt.Kind);
            Assert.NotEqual(Guid.Empty, loaded.Id);
        }
    }

    [Fact]
    public async Task Duplicate_token_is_rejected()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var now = new DateTime(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
        await using var ctx = db.NewContext();
        ctx.Add(new WebhookEndpoint { Name = "a", Token = "tok", TargetUrl = "https://a", CreatedAt = now });
        ctx.Add(new WebhookEndpoint { Name = "b", Token = "tok", TargetUrl = "https://b", CreatedAt = now });
        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync(TestContext.Current.CancellationToken));
    }
}
