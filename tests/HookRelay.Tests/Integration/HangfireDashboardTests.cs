using System.Net;
using HookRelay.Tests.Integration.Infrastructure;

namespace HookRelay.Tests.Integration;

[Collection("sql")]
public class HangfireDashboardTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Dashboard_is_closed_by_default()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/hangfire", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Dashboard_opens_when_flag_set()
    {
        await using var db = await TestDatabase.CreateAsync(sql);
        await using var factory = new HookRelayWebFactory(db, settings: new Dictionary<string, string?>
        {
            ["Hangfire:Dashboard:AllowAnonymous"] = "true"
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/hangfire", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Hangfire", await response.Content.ReadAsStringAsync(Ct));
    }
}
