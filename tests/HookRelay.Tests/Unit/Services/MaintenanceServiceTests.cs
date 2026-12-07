using HookRelay.Core.Services;
using HookRelay.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace HookRelay.Tests.Unit.Services;

public class MaintenanceServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Recover_uses_the_current_time_and_returns_the_count()
    {
        var repo = new FakeEventRepository { RecoverResult = 3 };
        var service = new MaintenanceService(repo, new FakeTimeProvider(Now), new RetentionSettings(30));

        Assert.Equal(3, await service.RecoverStuckAsync(TestContext.Current.CancellationToken));
        Assert.Equal([Now.UtcDateTime], repo.RecoverCalls);
    }

    [Fact]
    public async Task Retention_cutoff_is_now_minus_the_configured_days()
    {
        var repo = new FakeEventRepository { DeleteResult = 2 };
        var service = new MaintenanceService(repo, new FakeTimeProvider(Now), new RetentionSettings(7));

        Assert.Equal(2, await service.ApplyRetentionAsync(TestContext.Current.CancellationToken));
        Assert.Equal([Now.UtcDateTime.AddDays(-7)], repo.DeleteCalls);
    }
}
