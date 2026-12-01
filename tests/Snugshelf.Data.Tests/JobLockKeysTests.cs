using Snugshelf.Core.Data;

namespace Snugshelf.Data.Tests;

/// <summary>Lock-Katalog (D60): Ränge, globale Reihenfolge, nur Katalog-Schlüssel, Freigabe bei Abbruch.</summary>
public class JobLockKeysTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Catalog_order_matches_the_documented_ranks()
    {
        var library = Guid.CreateVersion7();
        var source = Guid.CreateVersion7();
        var channel = Guid.CreateVersion7();
        string[] expected =
        [
            JobLockKeys.Backup, JobLockKeys.Scan(library), JobLockKeys.Channel(channel), JobLockKeys.CleanupRun, JobLockKeys.ImportRematch,
            JobLockKeys.ImportSource(source), JobLockKeys.Trash, JobLockKeys.Keys, JobLockKeys.AdminSet,
        ];
        var shuffled = expected.Reverse().ToList();

        shuffled.Sort(JobLockKeys.Compare);

        Assert.Equal(expected, shuffled);
    }

    [Fact]
    public void Same_rank_sorts_by_the_text_of_the_id()
    {
        var a = Guid.Parse("0a000000-0000-7000-8000-000000000000");
        var b = Guid.Parse("b0000000-0000-7000-8000-000000000000");

        Assert.True(JobLockKeys.Compare(JobLockKeys.ImportSource(a), JobLockKeys.ImportSource(b)) < 0);
        Assert.Equal("import-source:0a000000-0000-7000-8000-000000000000", JobLockKeys.ImportSource(a));
    }

    [Fact]
    public async Task Unknown_keys_are_rejected()
    {
        var locks = new InProcessJobLock();

        Assert.Throws<ArgumentException>(() => JobLockKeys.Rank("something"));
        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync("something", Ct));
    }

    [Fact]
    public async Task AcquireAll_takes_keys_in_catalog_order_once()
    {
        var recorder = new RecordingLock();
        var library = Guid.CreateVersion7();

        await using (await recorder.AcquireAllAsync([JobLockKeys.Trash, JobLockKeys.CleanupRun, JobLockKeys.Scan(library), JobLockKeys.Trash], Ct))
        {
            Assert.Equal([JobLockKeys.Scan(library), JobLockKeys.CleanupRun, JobLockKeys.Trash], recorder.Acquired);
        }

        Assert.Equal([JobLockKeys.Trash, JobLockKeys.CleanupRun, JobLockKeys.Scan(library)], recorder.Released);
    }

    [Fact]
    public async Task AcquireAll_releases_what_it_holds_when_waiting_is_cancelled()
    {
        var locks = new InProcessJobLock();
        await using var held = await locks.AcquireAsync(JobLockKeys.Trash, Ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => locks.AcquireAllAsync([JobLockKeys.CleanupRun, JobLockKeys.Trash], cancel.Token));

        await using var again = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, Ct);
        Assert.NotNull(again);
    }

    private sealed class RecordingLock : IJobLock
    {
        public List<string> Acquired { get; } = [];

        public List<string> Released { get; } = [];

        public Task<IAsyncDisposable?> TryAcquireAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable?>(Take(key));

        public Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult<IAsyncDisposable>(Take(key));

        private Releaser Take(string key)
        {
            Acquired.Add(key);
            return new Releaser(() => Released.Add(key));
        }

        private sealed class Releaser(Action release) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                release();
                return ValueTask.CompletedTask;
            }
        }
    }
}
