using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Configuration;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sync;
using Snugshelf.Tests.Shared;

namespace Snugshelf.Import.Tests.Sync;

public sealed class ImportScheduleClockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_clock_jump_takes_one_round_not_one_per_missed_interval()
    {
        var time = new TimerCountingTimeProvider(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
        using var services = new ServiceCollection().AddSingleton(new SnugshelfSettings()).BuildServiceProvider();
        using var schedule = new ImportScheduleService(services, time, new ImportRunOptions(), NullLogger<ImportScheduleService>.Instance);
        await schedule.StartAsync(Ct);
        await time.TimerCreated.WaitAsync(Ct);

        time.Advance(TimeSpan.FromDays(91));

        Assert.Equal(1, time.Firings);
        await schedule.StopAsync(Ct);
    }
}
