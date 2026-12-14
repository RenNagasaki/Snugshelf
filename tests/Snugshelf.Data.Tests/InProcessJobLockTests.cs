using Snugshelf.Core.Data;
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

    private sealed class OneLockCatalog(string addonId, string name, int rank) : IAddonLockCatalog
    {
        public bool IsRegistered(string id, string lockName, int lockRank) => id == addonId && lockName == name && lockRank == rank;
    }

    [Fact]
    public async Task A_registered_addon_key_locks_like_a_core_key_suffix_included()
    {
        var locks = new InProcessJobLock(new OneLockCatalog("org.example.full", "sync", 150));
        var key = JobLockKeys.Addon(150, "org.example.full", "sync", "a");

        await using var held = await locks.AcquireAsync(key, Ct);

        Assert.Null(await locks.TryAcquireAsync(key, Ct));
        await using var other = await locks.TryAcquireAsync(JobLockKeys.Addon(150, "org.example.full", "sync", "b"), Ct);
        Assert.NotNull(other);
    }

    [Theory]
    [InlineData("addon:150:org.example.full:other")]
    [InlineData("addon:151:org.example.full:sync")]
    [InlineData("addon:150:org.example.other:sync")]
    public async Task An_addon_key_not_registered_with_that_name_and_rank_is_refused(string key)
    {
        var locks = new InProcessJobLock(new OneLockCatalog("org.example.full", "sync", 150));

        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync(key, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => locks.TryAcquireAsync(key, Ct));
    }

    [Fact]
    public async Task Without_addons_every_addon_key_is_refused()
    {
        var locks = new InProcessJobLock();

        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync(JobLockKeys.Addon(150, "org.example.full", "sync"), Ct));
    }
}
