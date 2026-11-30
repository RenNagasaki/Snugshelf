using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Configuration;
using Snugshelf.Scanning.Triggers;
using Snugshelf.Tests.Shared;

namespace Snugshelf.Scanning.Tests;

public sealed class ScanTriggerClockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_clock_jump_takes_one_round_not_one_per_missed_interval()
    {
        var time = new TimerCountingTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        using var services = new ServiceCollection().AddSingleton(new SnugshelfSettings()).BuildServiceProvider();
        using var trigger = new ScanTriggerService(services, time, NullLogger<ScanTriggerService>.Instance);
        await trigger.StartAsync(Ct);
        await time.TimerCreated.WaitAsync(Ct);

        time.Advance(TimeSpan.FromDays(91));

        Assert.Equal(1, time.Firings);
        await trigger.StopAsync(Ct);
    }
}
