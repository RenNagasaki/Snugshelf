using Snugshelf.Data;

namespace Snugshelf.Data.Tests;

public class InProcessJobLockTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Second_try_on_the_same_key_fails_until_released()
    {
        var locks = new InProcessJobLock();

        var first = await locks.TryAcquireAsync("scan:1", Ct);
        Assert.NotNull(first);
        Assert.Null(await locks.TryAcquireAsync("scan:1", Ct));
        Assert.NotNull(await locks.TryAcquireAsync("scan:2", Ct));

        await first.DisposeAsync();
        await first.DisposeAsync(); // doppelt freigeben gibt nicht zweimal frei
        var again = await locks.TryAcquireAsync("scan:1", Ct);
        Assert.NotNull(again);
        Assert.Null(await locks.TryAcquireAsync("scan:1", Ct));
    }

    [Fact]
    public async Task Acquire_waits_for_the_holder()
    {
        var locks = new InProcessJobLock();
        var held = await locks.AcquireAsync("keys", Ct);

        var waiting = locks.AcquireAsync("keys", Ct);
        await Task.Delay(50, Ct);
        Assert.False(waiting.IsCompleted);

        await held.DisposeAsync();
        await using var next = await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task Waiting_can_be_cancelled()
    {
        var locks = new InProcessJobLock();
        await using var held = await locks.AcquireAsync("trash", Ct);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => locks.AcquireAsync("trash", cts.Token));
    }
}
