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
    public void The_addon_install_key_ranks_15_between_backup_and_scan()
    {
        var install = JobLockKeys.AddonInstall("org.example.x");
        var scan = JobLockKeys.Scan(Guid.Parse("00000000-0000-7000-8000-000000000001"));

        Assert.Equal("addon-install:org.example.x", install);
        Assert.Equal(15, JobLockKeys.Rank(install));
        Assert.True(JobLockKeys.Compare(JobLockKeys.Backup, install) < 0);
        Assert.True(JobLockKeys.Compare(install, scan) < 0);
        Assert.True(JobLockKeys.Compare(JobLockKeys.AddonInstall("org.example.a"), JobLockKeys.AddonInstall("org.example.b")) < 0);
        Assert.Throws<ArgumentException>(() => JobLockKeys.AddonInstall(""));
    }

    [Fact]
    public async Task The_addon_install_key_is_in_the_catalog_and_taken_once()
    {
        var locks = new InProcessJobLock();
        var key = JobLockKeys.AddonInstall("org.example.x");

        await using var held = await locks.TryAcquireAsync(key, Ct);
        var second = await locks.TryAcquireAsync(key, Ct);

        Assert.NotNull(held);
        Assert.Null(second);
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
    public void Request_keys_carry_the_catalogue_provider_and_old_core_keys_are_unknown()
    {
        var service = Guid.Parse("0193a1b2-0000-7000-8000-00000000000c");
        var tvdb = Core.Catalogue.CatalogueId.Parse("tvdb:121361");

        var matrix = Core.Catalogue.CatalogueId.Parse("tmdb:603");
        Assert.Equal("request-title:movie:tmdb:603", JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Movie, matrix));
        Assert.Equal("request-send:0193a1b2-0000-7000-8000-00000000000c:tmdb:603", JobLockKeys.RequestSend(service, matrix));
        Assert.Equal("request-title:show:tvdb:121361", JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Show, tvdb));
        Assert.Equal("request-send:0193a1b2-0000-7000-8000-00000000000c:tvdb:121361", JobLockKeys.RequestSend(service, tvdb));
        Assert.Equal((33, 34), (JobLockKeys.Rank(JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Movie, tvdb)), JobLockKeys.Rank(JobLockKeys.RequestSend(service, tvdb))));
        Assert.Throws<ArgumentException>(() => JobLockKeys.RequestSend(service, default));
        Assert.Throws<ArgumentException>(() => JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Movie, default));
        Assert.Throws<ArgumentException>(() => JobLockKeys.Rank("arr-request:Movie:603"));
        Assert.Throws<ArgumentException>(() => JobLockKeys.Rank("youtube-account:0193a1b2-0000-7000-8000-00000000000c"));
    }

    [Fact]
    public void Title_keys_sort_before_every_send_key_and_send_keys_by_service()
    {
        var a = Guid.Parse("0a000000-0000-7000-8000-000000000000");
        var b = Guid.Parse("b0000000-0000-7000-8000-000000000000");
        var matrix = Core.Catalogue.CatalogueId.Parse("tmdb:603");
        var other = Core.Catalogue.CatalogueId.Parse("tmdb:999");
        string[] expected =
        [
            JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Movie, matrix), JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Show, other),
            JobLockKeys.RequestSend(a, other), JobLockKeys.RequestSend(b, matrix),
        ];
        var shuffled = new List<string> { expected[3], expected[1], expected[2], expected[0] };

        shuffled.Sort(JobLockKeys.Compare);

        Assert.Equal(expected, shuffled);
    }

    [Fact]
    public async Task Unknown_keys_are_rejected()
    {
        var locks = new InProcessJobLock();

        Assert.Throws<ArgumentException>(() => JobLockKeys.Rank("something"));
        await Assert.ThrowsAsync<ArgumentException>(() => locks.AcquireAsync("something", Ct));
    }

    [Fact]
    public void An_addon_key_ranks_after_every_core_key_and_carries_its_rank()
    {
        var id = Guid.CreateVersion7();
        string[] core =
        [
            JobLockKeys.Backup, JobLockKeys.Scan(id), JobLockKeys.Channel(id), JobLockKeys.CleanupRun, JobLockKeys.MediaRequestUser(id),
            JobLockKeys.RequestTitle(Core.Entities.DiscoverKind.Movie, Core.Catalogue.CatalogueId.Parse("tmdb:603")),
            JobLockKeys.RequestSend(id, Core.Catalogue.CatalogueId.Parse("tmdb:603")), JobLockKeys.ImportRematch, JobLockKeys.ImportSource(id),
            JobLockKeys.Trash, JobLockKeys.Keys, JobLockKeys.AdminSet,
        ];
        var lowest = JobLockKeys.Addon(100, "org.example.full", "sync");
        var highest = JobLockKeys.Addon(199, "org.example.full", "sync", "item:" + id.ToString("D"));

        Assert.Equal("addon:100:org.example.full:sync", lowest);
        Assert.Equal("addon:199:org.example.full:sync:item:" + id.ToString("D"), highest);
        Assert.Equal((100, 199), (JobLockKeys.Rank(lowest), JobLockKeys.Rank(highest)));
        Assert.All(core, key => Assert.True(JobLockKeys.Compare(key, lowest) < 0, key));
        Assert.True(JobLockKeys.Compare(lowest, highest) < 0);
        Assert.True(JobLockKeys.TryParseAddon(highest, out var rank, out var addonId, out var name));
        Assert.Equal((199, "org.example.full", "sync"), (rank, addonId, name));
        Assert.False(JobLockKeys.TryParseAddon(JobLockKeys.Trash, out _, out _, out _));
    }

    [Theory]
    [InlineData("addon:99:org.example.full:sync")]
    [InlineData("addon:200:org.example.full:sync")]
    [InlineData("addon:1x0:org.example.full:sync")]
    [InlineData("addon:150:org.example.full")]
    [InlineData("addon:150::sync")]
    [InlineData("addon:150:org.example.full:")]
    public void A_malformed_addon_key_or_a_rank_outside_the_band_is_a_programming_error(string key) =>
        Assert.Throws<ArgumentException>(() => JobLockKeys.Rank(key));

    [Theory]
    [InlineData(99)]
    [InlineData(200)]
    public void The_key_factory_refuses_a_rank_outside_the_band(int rank) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => JobLockKeys.Addon(rank, "org.example.full", "sync"));

    [Fact]
    public void The_key_factory_refuses_a_colon_in_id_or_name() =>
        Assert.Throws<ArgumentException>(() => JobLockKeys.Addon(150, "org.example.full", "a:b"));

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
