using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Addons.TmdbNfoUpgrade;

/// <summary>
/// One database started by a row of images with the settings of the previous one (only <c>Metadata:TmdbApiKey</c>): the
/// image that brought <c>snugshelf.tmdb</c> and <c>snugshelf.nfo</c> (no later first-party addon), or the previous one,
/// simulated by the bundle without these two. The simulation knows none of the previous image's built-in provider code, so
/// it shows only what becomes of rows. Every start has a clock that stands until the test moves it.
/// </summary>
internal sealed class TmdbNfoUpgradeHost : IDisposable
{
    public const string MappingPath = "/Fribb/anime-lists/master/anime-list-full.json";

    /// <summary>When the first new image starts, a day after <see cref="OldTmdbData.StoredAt"/>.</summary>
    public static readonly DateTimeOffset Start = OldTmdbData.StoredAt.AddDays(1);

    private static readonly TestFirstPartyBundle NewBundle = new(FoldersWithout(AddonFixtures.ArrId, AddonFixtures.PlexId));

    private static readonly TestFirstPartyBundle PreviousBundle = new(FoldersWithout(AddonFixtures.ArrId, AddonFixtures.PlexId, AddonFixtures.TmdbId, AddonFixtures.NfoId));

    private ArmedClock _clock = new(Start);

    private TmdbNfoUpgradeHost(TestDatabase db) => Db = db;

    private static IReadOnlyList<string> FoldersWithout(params string[] addonIds) =>
        [.. addonIds.Select(TestFirstPartyBundle.FoldersWithout).Aggregate((left, next) => [.. left.Intersect(next)])];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db { get; }

    /// <summary>TMDB and its image host.</summary>
    public FakeWeb Web { get; } = UpgradeScene.Web();

    public FakeWeb Mapping { get; } = new FakeWeb().Json(MappingPath, """
        [{"anilist_id":1,"themoviedb_id":{"tv":30991}},{"anilist_id":2,"themoviedb_id":{"movie":[149,150]}},{"anilist_id":17,"themoviedb_id":4242}]
        """);

    /// <summary>A database the previous image has run on, without any title.</summary>
    public static async Task<TmdbNfoUpgradeHost> CreateAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = new TmdbNfoUpgradeHost(await TestDatabase.CreateAsync(kind, postgres, Ct));
        await host.StartPreviousAsync(UpgradeScene.ScannedAt, _ => Task.FromResult(0));
        return host;
    }

    /// <summary>A database the previous image has run on and filled with <see cref="OldTmdbData"/>.</summary>
    public static async Task<(TmdbNfoUpgradeHost Host, OldTmdbData Old)> CreateOldAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = await CreateAsync(kind, postgres);
        return (host, await OldTmdbData.SeedAsync(host.Db));
    }

    public Task<T> StartNewAsync<T>(DateTimeOffset at, Func<ItemHost, Task<T>> read) => StartAsync(NewBundle, at, read);

    public Task<T> StartPreviousAsync<T>(DateTimeOffset at, Func<ItemHost, Task<T>> read) => StartAsync(PreviousBundle, at, read);

    private async Task<T> StartAsync<T>(TestFirstPartyBundle bundle, DateTimeOffset at, Func<ItemHost, Task<T>> read)
    {
        _clock = new ArmedClock(at);
        var host = await AddonFixtures.StartAsync(Db, s =>
        {
            // Without a key of the addon's own name, as an operator who changed nothing.
            FakeProviders.Use(s, Web, withTmdb: false, animeMapping: Mapping);
            s.UseFirstPartyBundle(bundle);
            s.AddSingleton<TimeProvider>(_clock);
        }, ("Metadata:TmdbApiKey", "old-key"), ("Library:FileWatcher", "false"));
        try
        {
            return await read(host);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    /// <summary>Lets the addon's timer run for the first time and waits for the job it queues.</summary>
    public async Task<Job> RunMappingTimerAsync(ItemHost host)
    {
        var known = await MappingJobIdsAsync();
        await _clock.ArmedAsync(TimeSpan.FromMinutes(2));
        _clock.Advance(TimeSpan.FromMinutes(2));
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            if ((await MappingJobIdsAsync()).Except(known).ToList() is [var id])
                return await host.WaitForJobAsync(id);
            Assert.True(DateTime.UtcNow < deadline, "The timer queued no job.\n" + host.Host.Messages);
            await Task.Delay(20, Ct);
        }
    }

    private async Task<List<Guid>> MappingJobIdsAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return await context.Jobs.Where(j => j.Kind == FakeProviders.AnimeMappingJobKind).Select(j => j.Id).ToListAsync(Ct);
    }

    /// <summary>One <c>metadata-refresh</c> per library, one after the other.</summary>
    public static async Task RefreshAsync(ItemHost host)
    {
        foreach (var library in new[] { UpgradeScene.Movies, UpgradeScene.Shows, UpgradeScene.GermanShows })
        {
            var queued = await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(
                JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, library, new MetadataRefreshJobParameters()), Ct);
            var job = await host.WaitForJobAsync(queued.JobId);
            Assert.Equal(0, JsonDocument.Parse(job.Result!).RootElement.GetProperty("noProvider").GetInt32());
        }
    }

    public Task<DatabaseRows> RowsAsync() => DatabaseRows.ReadAsync(Db);

    public Task<IReadOnlyList<string>> StoredAsync() => UpgradeScene.StoredAsync(Db);

    /// <summary>The addon rows of TMDB and NFO as <c>addon scope key</c> to their JSON.</summary>
    public async Task<SortedDictionary<string, string>> AddonRowsAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        var rows = await context.AddonData.AsNoTracking().Where(d => d.AddonId == AddonFixtures.TmdbId || d.AddonId == AddonFixtures.NfoId).ToListAsync(Ct);
        return new SortedDictionary<string, string>(rows.ToDictionary(d => $"{d.AddonId} {d.Scope} {d.Key}", d => d.Value), StringComparer.Ordinal);
    }

    /// <summary>The rows <see cref="Mapping"/> leaves when it is loaded at <paramref name="loadedAt"/>.</summary>
    public static SortedDictionary<string, string> MappingRows(DateTimeOffset loadedAt)
    {
        const string prefix = AddonFixtures.TmdbId + " Global anime-mapping";
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var digit in "0123456789abcdef")
            rows[$"{prefix}/{digit}"] = digit switch { '1' => """{"1":"tv:30991","17":"4242"}""", '2' => """{"2":"movie:149"}""", _ => "{}" };
        rows[prefix + "-loaded"] = JsonSerializer.Serialize(new { loadedAt });
        return rows;
    }

    /// <summary>The first-party addons as <c>id status</c>.</summary>
    public async Task<IReadOnlyList<string>> AddonStatesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.AddonStates.AsNoTracking().ToListAsync(Ct)).Select(a => $"{a.AddonId} {a.Status}").Order(StringComparer.Ordinal)];
    }

    /// <summary>Every job as <c>kind state error</c> in the order of creation.</summary>
    public async Task<IReadOnlyList<string>> JobsAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.Jobs.AsNoTracking().ToListAsync(Ct)).OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).Select(j => $"{j.Kind} {j.State} {j.Error}".TrimEnd())];
    }

    public async Task<IReadOnlyList<string>> NoticesAsync()
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return [.. (await context.AdminNotices.AsNoTracking().ToListAsync(Ct)).Select(n => $"{n.Code}|{n.Scope}").Order(StringComparer.Ordinal)];
    }

    public void AssertOldMappingFileUntouched()
    {
        var file = OldTmdbData.MappingFile(Db);
        Assert.Equal((OldTmdbData.OldMapping, OldTmdbData.StoredAt.UtcDateTime), (File.ReadAllText(file), File.GetLastWriteTimeUtc(file)));
        Assert.Equal([file], Directory.EnumerateFiles(Path.GetDirectoryName(file)!));
    }

    public void Dispose() => Db.Dispose();

    /// <summary>A fake clock that reports when a wait of a given length was started on it.</summary>
    private sealed class ArmedClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly ConcurrentDictionary<TimeSpan, TaskCompletionSource> _armed = new();

        public Task ArmedAsync(TimeSpan due) => Signal(due).Task.WaitAsync(ItemHost.Wait, Ct);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Signal(dueTime).TrySetResult();
            return timer;
        }

        private TaskCompletionSource Signal(TimeSpan due) =>
            _armed.GetOrAdd(due, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
