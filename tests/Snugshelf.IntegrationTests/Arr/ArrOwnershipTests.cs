using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Managers;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// Ownership by path (D145) over the shared-folder fixtures (<c>tests/fixtures/arr/shared</c>): Radarr and Radarr 4K share
/// <c>Dune (2021)</c>, Sonarr and Sonarr 4K share <c>One Piece</c>. Also coverage, <c>dateAdded</c> by kind and the
/// webhook by kind, all without any library link.
/// </summary>
public sealed class ArrOwnershipTests(PostgresFixture postgres)
{
    private const string Dune1080 = "Dune (2021)/Dune (2021) - 1080p.mkv";
    private const string Dune2160 = "Dune (2021)/Dune (2021) - 2160p.mkv";
    private const string OnePieceS01E02 = "One Piece/Season 01/One Piece - S01E02 - Enter the Great Swordsman [WEBDL-1080p].mkv";
    private const string OnePieceS02E01 = "One Piece/Season 02/One Piece - S02E01 - Rivals [WEBDL-2160p].mkv";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Shared(ArrTestHost Running, string Movies, string Tv, Guid Radarr, Guid Radarr4K, Guid Sonarr, Guid Sonarr4K) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Running.DisposeAsync();
    }

    private async Task<Shared> SharedAsync(DatabaseKind kind)
    {
        var running = await ArrTestHost.StartAsync(kind, postgres);
        running.Arr.UseSharedFolderFixtures();
        var movies = running.Folder("movies");
        var tv = running.Folder("tv");
        await running.CreateLibraryAsync(VideoTypeNames.Movies, movies);
        await running.CreateLibraryAsync(VideoTypeNames.Shows, tv);
        var radarr = await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", movies));
        var radarr4k = await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/movies", movies));
        var sonarr = await running.CreateInstanceAtAsync(ArrKind.Sonarr, "sonarr.test", new ArrMapping("/tv", tv));
        var sonarr4k = await running.CreateInstanceAtAsync(ArrKind.Sonarr, "sonarr4k.test", new ArrMapping("/tv", tv));
        return new Shared(running, movies, tv, radarr.Instance.Id, radarr4k.Instance.Id, sonarr.Instance.Id, sonarr4k.Instance.Id);
    }

    private static ArrOwnershipQuery Query(string folder, string relative, string provider, string id) =>
        new(Path.Combine(folder, relative), new Dictionary<string, string> { [provider] = id });

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Snapshot_resolves_shared_folders_by_file_and_loads_episode_files_once_per_sonarr_instance(DatabaseKind kind)
    {
        await using var shared = await SharedAsync(kind);
        var ownership = shared.Running.Host.Services.GetRequiredService<IArrOwnership>();
        var log = shared.Running.Arr.Log;
        log.Clear();

        var movies = await ownership.LoadAsync(ContentKind.Movie, Ct);
        Assert.True(movies.Complete);
        Assert.Equal([shared.Radarr, shared.Radarr4K], movies.Instances.Select(i => i.InstanceId).Order());
        var dune = await movies.ResolveAsync([Query(shared.Movies, Dune2160, "tmdb", "438631"), Query(shared.Movies, Dune1080, "tmdb", "438631")], Ct);
        Assert.Equal([ArrOwnership.Owned(shared.Radarr4K, 61, 611), ArrOwnership.Owned(shared.Radarr, 51, 511)], dune);
        Assert.Equal(["GET radarr.test/api/v3/movie", "GET radarr4k.test/api/v3/movie"], log.Select(r => r.WithHost).Order(StringComparer.Ordinal));

        log.Clear();
        var shows = await ownership.LoadAsync(ContentKind.Series, Ct);
        Assert.True(shows.Complete);
        var queries = new[] { Query(shared.Tv, OnePieceS02E01, "tvdb", "81797"), Query(shared.Tv, OnePieceS01E02, "tvdb", "81797") };
        var onePiece = await shows.ResolveAsync(queries, Ct);
        Assert.Equal([ArrOwnership.Owned(shared.Sonarr4K, 81, 821), ArrOwnership.Owned(shared.Sonarr, 71, 712)], onePiece);
        // Both series are candidates of the shared folder: one episodefile call per instance, and only for the tie.
        Assert.Equal(
            ["GET sonarr.test/api/v3/episodefile?seriesId=71", "GET sonarr.test/api/v3/series",
                "GET sonarr4k.test/api/v3/episodefile?seriesId=81", "GET sonarr4k.test/api/v3/series"],
            log.Select(r => r.WithHost).Order(StringComparer.Ordinal));

        // The snapshot caches the episode files: resolving again asks nothing.
        log.Clear();
        Assert.Equal(onePiece, await shows.ResolveAsync(queries, Ct));
        Assert.Empty(log);
    }

    [Fact]
    public async Task An_unreachable_instance_makes_the_snapshot_incomplete_and_only_exact_file_matches_stay_owned()
    {
        await using var shared = await SharedAsync(DatabaseKind.Sqlite);
        shared.Running.Arr.DownHosts["radarr4k.test"] = true;

        var snapshot = await shared.Running.Host.Services.GetRequiredService<IArrOwnership>().LoadAsync(ContentKind.Movie, Ct);

        Assert.False(snapshot.Complete);
        Assert.Equal(ArrInstanceState.Unreachable, Assert.Single(snapshot.Instances, i => i.InstanceId == shared.Radarr4K).State);
        Assert.Equal(ArrInstanceState.Ok, Assert.Single(snapshot.Instances, i => i.InstanceId == shared.Radarr).State);
        var result = await snapshot.ResolveAsync([Query(shared.Movies, Dune1080, "tmdb", "438631"), Query(shared.Movies, Dune2160, "tmdb", "438631")], Ct);
        Assert.Equal([ArrOwnership.Owned(shared.Radarr, 51, 511), ArrOwnership.Unknown], result);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Coverage_lists_the_instances_whose_root_lies_in_a_library_folder(DatabaseKind kind)
    {
        await using var running = await ArrTestHost.StartAsync(kind, postgres);
        var media = running.Folder("media");
        var moviesRoot = running.Folder(Path.Combine("media", "movies"));
        var movies = await running.CreateLibraryAsync(VideoTypeNames.Movies, media);
        var tv = running.Folder("tv");
        var shows = await running.CreateLibraryAsync(VideoTypeNames.Shows, tv);
        var clips = await running.CreateLibraryAsync(VideoTypeNames.Clips, running.Folder("clips"));
        var radarr = (await running.CreateInstanceAsync(ArrKind.Radarr, new ArrMapping("/movies", moviesRoot))).Instance;
        // Sonarr's /tv has no mapping and stays /tv: it covers no library.
        await running.CreateInstanceAsync(ArrKind.Sonarr);
        // A Radarr root mapped into the shows library folder: the content kinds differ, so it covers nothing.
        await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/movies", tv));

        var coverage = await running.ReadAsync<List<ArrLibraryCoverageView>>(await running.SendAsync(HttpMethod.Get, "/integrations/arr/libraries"), HttpStatusCode.OK);
        Assert.Equal(
            [
                new ArrLibraryCoverageView(movies.Id, ArrKind.Radarr, [radarr.Id], true),
                new ArrLibraryCoverageView(shows.Id, ArrKind.Sonarr, [], true),
                new ArrLibraryCoverageView(clips.Id, null, [], true),
            ],
            coverage.OrderBy(c => c.LibraryId == movies.Id ? 0 : c.LibraryId == shows.Id ? 1 : 2),
            CoverageComparer.Instance);

        running.Arr.DownHosts["radarr.test"] = true;
        var down = await running.ReadAsync<List<ArrLibraryCoverageView>>(await running.SendAsync(HttpMethod.Get, "/integrations/arr/libraries"), HttpStatusCode.OK);
        var moviesDown = Assert.Single(down, c => c.LibraryId == movies.Id);
        Assert.Equal((0, false), (moviesDown.InstanceIds.Count, moviesDown.Complete));
        Assert.True(Assert.Single(down, c => c.LibraryId == shows.Id).Complete);
    }

    [Fact]
    public async Task DateAdded_by_kind_is_the_earliest_date_any_instance_reports()
    {
        await using var shared = await SharedAsync(DatabaseKind.Sqlite);
        // Radarr 4K reports the 1080p file too, with an earlier date than Radarr (2022-01-05).
        var file = shared.Running.Arr.Scenarios["radarr4k.test"].MovieFiles[0]!;
        file["path"] = "/movies/" + Dune1080;
        file["dateAdded"] = "2021-12-24T08:00:00Z";
        var dates = shared.Running.Host.Services.GetRequiredService<IArrDateAdded>();

        var result = await dates.GetByPathAsync(ContentKind.Movie, [shared.Movies], Ct);

        var (path, added) = Assert.Single(result);
        Assert.Equal(Path.Combine(shared.Movies, Dune1080), path);
        Assert.Equal(new DateTimeOffset(2021, 12, 24, 8, 0, 0, TimeSpan.Zero), added);
        // Folders of other libraries do not count.
        Assert.Empty(await dates.GetByPathAsync(ContentKind.Movie, [shared.Tv], Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Webhook_of_any_instance_schedules_a_scan_for_a_library_of_its_kind_never_for_clips(DatabaseKind kind)
    {
        await using var running = await ArrTestHost.StartAsync(kind, postgres);
        var movies = running.Folder("movies");
        var clipsFolder = running.Folder("clips");
        var library = await running.CreateLibraryAsync(VideoTypeNames.Movies, movies);
        await running.CreateLibraryAsync(VideoTypeNames.Clips, clipsFolder);
        var radarr4k = await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/movies", movies));
        var radarrIntoClips = await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", clipsFolder));
        var payload = ArrFixtures.Read("radarr-webhook-download.json");

        var scheduled = await running.ReadAsync<ArrWebhookOutcome>(await running.HookAsync(radarr4k.Instance.Id, radarr4k.WebhookSecret, payload), HttpStatusCode.OK);
        var ignored = await running.ReadAsync<ArrWebhookOutcome>(await running.HookAsync(radarrIntoClips.Instance.Id, radarrIntoClips.WebhookSecret, payload), HttpStatusCode.OK);
        await running.Host.Services.GetRequiredService<ManagerScanDebouncer>().FlushAsync(all: true, Ct);

        Assert.Equal((1, 0), (scheduled.Folders, scheduled.Ignored));
        Assert.Equal((0, 1), (ignored.Folders, ignored.Ignored));
        var job = Assert.Single(await running.ScanJobsAsync());
        Assert.Equal(library.Id, job.TargetId);
        var parameters = JsonSerializer.Deserialize<ScanJobParameters>(job.Parameters, JobJson.Options)!;
        Assert.Equal([Path.Combine(movies, "Quiet Orbit (2021)")], parameters.Folders);
    }

    private sealed class CoverageComparer : IEqualityComparer<ArrLibraryCoverageView>
    {
        public static readonly CoverageComparer Instance = new();

        public bool Equals(ArrLibraryCoverageView? x, ArrLibraryCoverageView? y) =>
            x is not null && y is not null && x.LibraryId == y.LibraryId && x.Kind == y.Kind && x.Complete == y.Complete
            && x.InstanceIds.SequenceEqual(y.InstanceIds);

        public int GetHashCode(ArrLibraryCoverageView obj) => obj.LibraryId.GetHashCode();
    }
}
