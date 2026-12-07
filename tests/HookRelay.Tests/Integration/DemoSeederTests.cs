using HookRelay.Infrastructure.Data.Seed;
using HookRelay.Infrastructure.Options;
using HookRelay.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class DemoSeederTests(SqlServerFixture sql)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static SeedOptions Enabled() => new()
    {
        Enabled = true,
        Token = "demo-fakeshop-payments",
        TargetUrl = "http://fakeshop:8080/webhooks/payments"
    };

    private static DemoSeeder Seeder(TestDatabase db, SeedOptions options) =>
        new(db.NewContext(), MsOptions.Create(options), new FakeTimeProvider(Now), NullLogger<DemoSeeder>.Instance);

    [Fact]
    public async Task Seeding_twice_creates_exactly_one_endpoint()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ct = TestContext.Current.CancellationToken;

        await Seeder(db, Enabled()).SeedAsync(ct);
        await Seeder(db, Enabled()).SeedAsync(ct);

        await using var ctx = db.NewContext();
        var ep = await ctx.Endpoints.SingleAsync(ct);
        Assert.Equal("FakeShop Payments", ep.Name);
        Assert.Equal("demo-fakeshop-payments", ep.Token);
        Assert.Equal("http://fakeshop:8080/webhooks/payments", ep.TargetUrl);
        Assert.False(ep.IsPaused);
        Assert.Null(ep.ArchivedAt);
        Assert.Equal(Now.UtcDateTime, ep.CreatedAt);
    }

    [Fact]
    public async Task Concurrent_seeding_creates_exactly_one_endpoint()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ct = TestContext.Current.CancellationToken;

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Seeder(db, Enabled()).SeedAsync(ct)));

        await using var ctx = db.NewContext();
        Assert.Equal(1, await ctx.Endpoints.CountAsync(ct));
    }

    [Fact]
    public async Task Disabled_seeding_does_nothing()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ct = TestContext.Current.CancellationToken;
        var options = Enabled();
        options.Enabled = false;

        await Seeder(db, options).SeedAsync(ct);

        await using var ctx = db.NewContext();
        Assert.Equal(0, await ctx.Endpoints.CountAsync(ct));
    }

    [Fact]
    public async Task Existing_endpoint_with_the_token_is_left_untouched()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        var ct = TestContext.Current.CancellationToken;
        await using (var ctx = db.NewContext())
        {
            ctx.Endpoints.Add(new() { Name = "Renamed by user", Token = "demo-fakeshop-payments", TargetUrl = "https://elsewhere", CreatedAt = Now.UtcDateTime });
            await ctx.SaveChangesAsync(ct);
        }

        await Seeder(db, Enabled()).SeedAsync(ct);

        await using var check = db.NewContext();
        var ep = await check.Endpoints.SingleAsync(ct);
        Assert.Equal("Renamed by user", ep.Name);
        Assert.Equal("https://elsewhere", ep.TargetUrl);
    }
}
