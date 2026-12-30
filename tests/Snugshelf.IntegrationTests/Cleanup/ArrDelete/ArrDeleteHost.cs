using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Cleanup;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Cleanup.ArrDelete;

/// <summary>
/// Host für <c>DeleteViaArr</c> (<c>m4-arr-delete</c>): Radarr und Sonarr als <see cref="FakeArrScenario"/> mit Pfad-Mappings
/// <c>/movies</c> und <c>/tv</c> auf echte Ordner, je eine Bibliothek (without any instance link, D145: the instances own the
/// files by path), Items und Dateien wie im Fixture (Größe = *arr-<c>size</c>, auf der Platte nur ein paar Bytes).
/// <see cref="StartSharedAsync"/> uses the shared-folder fixtures instead: Radarr and Radarr 4K share <c>Dune (2021)</c>,
/// Sonarr and Sonarr 4K share <c>One Piece</c>. Scan und Refresh sind abgeschaltet, damit nichts außer der Aktion die Dateien
/// ändert. Ausgeführt wird über die echte Schritt-Schleife (<see cref="CleanupStepLoop"/>) mit der registrierten Aktion.
/// </summary>
internal sealed class ArrDeleteHost : IAsyncDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Guid? _lastInstanceId;

    private ArrDeleteHost(ItemHost host, FakeArrHandler arr) => (Host, Arr) = (host, arr);

    public ItemHost Host { get; private set; }

    public FakeArrHandler Arr { get; }

    public FakeArrScenario Scenario => Arr.Scenario!;

    public string Movies { get; private set; } = "";

    public string Tv { get; private set; } = "";

    public Guid RadarrId { get; private set; }

    public Guid SonarrId { get; private set; }

    /// <summary>Only in <see cref="StartSharedAsync"/>: the 4K instances.</summary>
    public Guid Radarr4KId { get; private set; }

    public Guid Sonarr4KId { get; private set; }

    public Guid MovieLibrary { get; private set; }

    public Guid ShowLibrary { get; private set; }

    /// <summary>Items und Dateien je Fixture-Schlüssel (<c>movie</c>, <c>show</c>, <c>s1</c>, <c>s1e1</c> …, Datei-IDs aus *arr).</summary>
    public Dictionary<string, Guid> Items { get; } = [];

    public Dictionary<int, (Guid FileId, Guid VersionId, string Path)> Files { get; } = [];

    public ICleanupAction Action => Host.Host.Services.GetRequiredService<CleanupActionRegistry>().For(CleanupAction.DeleteViaManager);

    public ICleanupUnmonitors Unmonitors => Host.Host.Services.GetRequiredService<ICleanupUnmonitors>();

    public static async Task<ArrDeleteHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, string movieTmdb = "800031")
    {
        var arr = new FakeArrHandler { Scenario = new FakeArrScenario() };
        var host = await ItemHost.StartAsync(kind, postgres, Services(arr));
        var running = new ArrDeleteHost(host, arr) { Movies = host.Folder("movies"), Tv = host.Folder("tv") };
        running.Scenario.Mappings["/movies"] = running.Movies;
        running.Scenario.Mappings["/tv"] = running.Tv;
        running.RadarrId = await running.CreateInstanceAsync(ArrApp.Radarr, "http://radarr.test", "/movies", running.Movies);
        running.SonarrId = await running.CreateInstanceAsync(ArrApp.Sonarr, "http://sonarr.test/base", "/tv", running.Tv);
        running.MovieLibrary = await running.CreateLibraryAsync(ItemHost.Movies, running.Movies);
        running.ShowLibrary = await running.CreateLibraryAsync(ItemHost.Shows, running.Tv);
        await running.SeedAsync(movieTmdb);
        arr.Log.Clear();
        return running;
    }

    /// <summary>
    /// Four instances over the shared-folder fixtures (<see cref="FakeArrHandler.UseSharedFolderFixtures"/>), created in the
    /// order radarr, radarr4k, sonarr, sonarr4k (so that is the instance-id order). Items: <c>dune</c> (tmdb 438631) with the
    /// 1080p version (file 511, Radarr) and the 2160p version (file 611, Radarr 4K); <c>onepiece</c> (tvdb 81797) with
    /// <c>s1</c>/<c>s1e1</c>/<c>s1e2</c> (files 711/712, Sonarr) and <c>s2</c>/<c>s2e1</c>/<c>s2e2</c> (files 821/822, Sonarr 4K).
    /// </summary>
    public static async Task<ArrDeleteHost> StartSharedAsync(DatabaseKind kind, PostgresFixture postgres, TimeProvider? clock = null)
    {
        var arr = new FakeArrHandler();
        arr.UseSharedFolderFixtures();
        var host = await ItemHost.StartAsync(kind, postgres, s =>
        {
            Services(arr)(s);
            if (clock is not null)
                s.AddSingleton(clock);
        });
        var running = new ArrDeleteHost(host, arr) { Movies = host.Folder("movies"), Tv = host.Folder("tv") };
        foreach (var scenario in arr.Scenarios.Values)
        {
            scenario.Mappings["/movies"] = running.Movies;
            scenario.Mappings["/tv"] = running.Tv;
        }
        running.RadarrId = await running.CreateInstanceAsync(ArrApp.Radarr, "http://radarr.test", "/movies", running.Movies, "Radarr");
        running.Radarr4KId = await running.CreateInstanceAsync(ArrApp.Radarr, "http://radarr4k.test", "/movies", running.Movies, "Radarr 4K");
        running.SonarrId = await running.CreateInstanceAsync(ArrApp.Sonarr, "http://sonarr.test", "/tv", running.Tv, "Sonarr");
        running.Sonarr4KId = await running.CreateInstanceAsync(ArrApp.Sonarr, "http://sonarr4k.test", "/tv", running.Tv, "Sonarr 4K");
        running.MovieLibrary = await running.CreateLibraryAsync(ItemHost.Movies, running.Movies);
        running.ShowLibrary = await running.CreateLibraryAsync(ItemHost.Shows, running.Tv);
        await running.SeedSharedAsync();
        arr.Log.Clear();
        return running;
    }

    public FakeArrScenario Of(string host) => Arr.Scenarios[host];

    private static Action<IServiceCollection> Services(FakeArrHandler arr) => s =>
    {
        s.UseArr(arr);
        s.AddSingleton<IJobHandler>(new NoJob(JobKinds.Scan));
        s.AddSingleton<IJobHandler>(new NoJob(JobKinds.MetadataRefresh));
    };

    /// <summary>Neustart auf derselben DB mit demselben *arr (Startschritt 12, Wiederaufnahme der Jobs).</summary>
    public async Task RestartAsync() => Host = await Host.RestartAsync(Services(Arr));

    private async Task<Guid> CreateInstanceAsync(ArrApp kind, string url, string from, string to, string? name = null)
    {
        // Guid.CreateVersion7 is random within one millisecond: the next instance id is only
        // greater than the last one once the clock has left that id's millisecond.
        if (_lastInstanceId is { } last)
        {
            var lastMs = UnixMillisecondsOf(last);
            if (!SpinWait.SpinUntil(() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > lastMs, TimeSpan.FromSeconds(5)))
                throw new InvalidOperationException($"The clock did not pass the millisecond of instance {last}.");
        }
        var response = await Host.SendAsync(HttpMethod.Post, "/integrations/arr",
            new { kind = kind.ToString().ToLowerInvariant(), name = name ?? kind.ToString(), baseUrl = url, apiKey = FakeArrHandler.ApiKey, pathMappings = new[] { new { from, to } } });
        var id = (await Host.ReadAsync<ArrCreatedData>(response, HttpStatusCode.Created)).Instance.Id;
        if (_lastInstanceId is { } previous && id.CompareTo(previous) <= 0)
            throw new InvalidOperationException($"Instance {id} ({name ?? kind.ToString()}) does not sort after {previous}: the tests rely on creation order = id order.");
        _lastInstanceId = id;
        return id;
    }

    private static long UnixMillisecondsOf(Guid version7)
    {
        var bytes = version7.ToByteArray(bigEndian: true);
        return ((long)bytes[0] << 40) | ((long)bytes[1] << 32) | ((long)bytes[2] << 24) | ((long)bytes[3] << 16) | ((long)bytes[4] << 8) | bytes[5];
    }

    private async Task<Guid> CreateLibraryAsync(string type, string folder)
    {
        var response = await Host.SendAsync(HttpMethod.Post, "/libraries", new { name = type, type, folders = new[] { folder } });
        return (await Host.ReadAsync<LibraryView>(response, HttpStatusCode.Created)).Id;
    }

    /// <summary>Film 31 mit zwei Versionen, Serie 41 mit Staffeln 1 und 2, Episoden S01E01, S01E02, S02E01 (Dateien wie in *arr) und S02E02 ohne Datei.</summary>
    private async Task SeedAsync(string movieTmdb)
    {
        await using var db = await Host.ContextAsync();
        var folders = await db.LibraryFolders.ToDictionaryAsync(f => f.LibraryId, f => f.Id, Ct);
        var now = DateTimeOffset.UtcNow;
        Item NewItem(Guid library, ItemKind kind, string title, Guid? parent = null, int? index = null, int? parentIndex = null) => new()
        {
            LibraryId = library, ParentId = parent, Kind = kind, Title = title, SortTitle = title, IndexNumber = index, ParentIndexNumber = parentIndex,
            AddedAt = now, AddedAtSource = AddedAtSource.Scan, CreatedAt = now, UpdatedAt = now,
        };
        void AddFile(Guid itemId, Guid library, JsonFile file)
        {
            var version = new MediaVersion { ItemId = itemId };
            var local = Scenario.Local(file.Path)!;
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllText(local, "media");
            var media = new MediaFile { MediaVersionId = version.Id, Path = local, Size = file.Size, MTime = now, LibraryFolderId = folders[library] };
            db.AddRange(version, media);
            Files[file.Id] = (media.Id, version.Id, local);
        }

        var movie = NewItem(MovieLibrary, VideoKinds.Movie, "Paper Lanterns");
        db.Items.Add(movie);
        db.ExternalIds.Add(new ExternalId { ItemId = movie.Id, Provider = "tmdb", Value = movieTmdb });
        foreach (var file in FileList(Scenario.MovieFiles).Where(f => f.Owner == 31))
            AddFile(movie.Id, MovieLibrary, file);
        Items["movie"] = movie.Id;

        var show = NewItem(ShowLibrary, VideoKinds.Show, "Tidal Hours");
        db.Items.Add(show);
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = "360041" });
        Items["show"] = show.Id;
        var files = FileList(Scenario.EpisodeFiles);
        foreach (var season in new[] { 1, 2 })
        {
            var s = NewItem(ShowLibrary, VideoKinds.Season, $"Season {season}", show.Id, season);
            db.Items.Add(s);
            Items[$"s{season}"] = s.Id;
            foreach (var episode in Scenario.Episodes.Where(e => (int)e!["seasonNumber"]! == season))
            {
                var number = (int)episode!["episodeNumber"]!;
                var e = NewItem(ShowLibrary, VideoKinds.Episode, (string)episode["title"]!, s.Id, number, season);
                db.Items.Add(e);
                Items[$"s{season}e{number}"] = e.Id;
                if (files.FirstOrDefault(f => f.Id == (int)episode["episodeFileId"]!) is { } file)
                    AddFile(e.Id, ShowLibrary, file);
            }
        }
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Dune with one version per Radarr instance, One Piece with season 1 in Sonarr and season 2 in Sonarr 4K.</summary>
    private async Task SeedSharedAsync()
    {
        await using var db = await Host.ContextAsync();
        var folders = await db.LibraryFolders.ToDictionaryAsync(f => f.LibraryId, f => f.Id, Ct);
        var now = DateTimeOffset.UtcNow;
        Item NewItem(Guid library, ItemKind kind, string title, Guid? parent = null, int? index = null, int? parentIndex = null) => new()
        {
            LibraryId = library, ParentId = parent, Kind = kind, Title = title, SortTitle = title, IndexNumber = index, ParentIndexNumber = parentIndex,
            AddedAt = now, AddedAtSource = AddedAtSource.Scan, CreatedAt = now, UpdatedAt = now,
        };
        void AddFile(Guid itemId, Guid library, FakeArrScenario scenario, JsonFile file)
        {
            var version = new MediaVersion { ItemId = itemId };
            var local = scenario.Local(file.Path)!;
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllText(local, "media");
            var media = new MediaFile { MediaVersionId = version.Id, Path = local, Size = file.Size, MTime = now, LibraryFolderId = folders[library] };
            db.AddRange(version, media);
            Files[file.Id] = (media.Id, version.Id, local);
        }

        var dune = NewItem(MovieLibrary, VideoKinds.Movie, "Dune");
        db.Items.Add(dune);
        db.ExternalIds.Add(new ExternalId { ItemId = dune.Id, Provider = "tmdb", Value = "438631" });
        Items["dune"] = dune.Id;
        foreach (var host in new[] { "radarr.test", "radarr4k.test" })
        {
            foreach (var file in FileList(Of(host).MovieFiles))
                AddFile(dune.Id, MovieLibrary, Of(host), file);
        }

        var show = NewItem(ShowLibrary, VideoKinds.Show, "One Piece");
        db.Items.Add(show);
        db.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tvdb", Value = "81797" });
        Items["onepiece"] = show.Id;
        var sonarrs = new[] { Of("sonarr.test"), Of("sonarr4k.test") };
        foreach (var season in new[] { 1, 2 })
        {
            var s = NewItem(ShowLibrary, VideoKinds.Season, $"Season {season}", show.Id, season);
            db.Items.Add(s);
            Items[$"s{season}"] = s.Id;
            foreach (var episode in sonarrs[0].Episodes.Where(e => (int)e!["seasonNumber"]! == season))
            {
                var number = (int)episode!["episodeNumber"]!;
                var e = NewItem(ShowLibrary, VideoKinds.Episode, (string)episode["title"]!, s.Id, number, season);
                db.Items.Add(e);
                Items[$"s{season}e{number}"] = e.Id;
                foreach (var scenario in sonarrs)
                {
                    var own = scenario.Episodes.Single(x => (int)x!["seasonNumber"]! == season && (int)x["episodeNumber"]! == number)!;
                    if (FileList(scenario.EpisodeFiles).FirstOrDefault(f => f.Id == (int)own["episodeFileId"]!) is { } file)
                        AddFile(e.Id, ShowLibrary, scenario, file);
                }
            }
        }
        await db.SaveChangesAsync(Ct);
    }

    private sealed record JsonFile(int Id, int Owner, string Path, long Size);

    private static List<JsonFile> FileList(System.Text.Json.Nodes.JsonArray list) =>
        [.. list.Select(f => new JsonFile((int)f!["id"]!, (int?)f["movieId"] ?? (int)f["seriesId"]!, (string)f["path"]!, (long)f["size"]!))];

    /// <summary>Kandidat in <c>Executing</c> für das Item (bzw. die Version) mit einer scharfen Regel im angegebenen Scope.</summary>
    public async Task<Guid> CandidateAsync(string item, CleanupScope scope, Guid? versionId = null)
    {
        var itemId = Items[item];
        Guid library;
        await using (var lookup = await Host.ContextAsync())
            library = await lookup.Items.Where(i => i.Id == itemId).Select(i => i.LibraryId).SingleAsync(Ct);
        var rule = new CleanupRule
        {
            Name = "r" + Guid.NewGuid().ToString("N")[..8], NameKey = Guid.NewGuid().ToString("N"), DryRun = false, GraceDays = 0,
            Action = CleanupAction.DeleteViaManager, Scope = scope, CreatedAt = T0, ChangedAt = T0,
        };
        var run = new CleanupRun { RuleId = rule.Id, StartedAt = T0 };
        var candidates = Host.Host.Services.GetRequiredService<ICleanupCandidates>();
        await using var db = await Host.ContextAsync();
        db.AddRange(rule, run);
        await db.SaveChangesAsync(Ct);
        await candidates.CreateOrMergeAsync(db, rule, [new CleanupMatch(itemId, versionId, library, item, 1, [], [])], T0, Ct);
        await db.SaveChangesAsync(Ct);
        var id = await db.CleanupCandidates.Where(c => c.ItemId == itemId && c.MediaVersionId == versionId && c.State == CleanupCandidateState.Pending)
            .Select(c => c.Id).SingleAsync(Ct);
        await candidates.BeginExecutingAsync(db, id, run.Id, T0, Ct);
        await db.SaveChangesAsync(Ct);
        return id;
    }

    /// <summary>Stand des Kandidaten aus der DB als <see cref="CleanupExecution"/> (wie ein Fortsetzen).</summary>
    public async Task<CleanupExecution> ExecutionAsync(Guid candidateId, CleanupScope scope)
    {
        await using var db = await Host.ContextAsync();
        var c = await db.CleanupCandidates.AsNoTracking().SingleAsync(x => x.Id == candidateId, Ct);
        return new CleanupExecution(c.Id, c.ItemId, c.MediaVersionId, c.LibraryId, scope, c.Step, CleanupFiles.Read(c.FilesDeleted));
    }

    /// <summary>
    /// Abgleich und Schritt-Schleife ab dem gespeicherten Stand, wie der Lauf es tut: one <see cref="CleanupRunCache"/> per call,
    /// so the ownership snapshot is loaded once per call and kind (a new call is a new run).
    /// </summary>
    public async Task<CleanupStepLoopResult> RunAsync(Guid candidateId, CleanupScope scope, ICleanupAction? action = null,
        CancellationToken? cancellationToken = null)
    {
        var token = cancellationToken ?? Ct;
        action ??= Action;
        var execution = (await ExecutionAsync(candidateId, scope)) with { Cache = new CleanupRunCache() };
        var plan = await action.PrepareAsync(execution, token);
        return await Host.Host.Services.GetRequiredService<CleanupStepLoop>().ExecuteAsync(action, execution, plan, token);
    }

    public async Task<CleanupCandidate> CandidateRowAsync(Guid candidateId)
    {
        await using var db = await Host.ContextAsync();
        return await db.CleanupCandidates.AsNoTracking().SingleAsync(c => c.Id == candidateId, Ct);
    }

    public async Task<List<ExternalPendingAction>> DutiesAsync()
    {
        await using var db = await Host.ContextAsync();
        return await db.ExternalPendingActions.AsNoTracking().ToListAsync(Ct);
    }

    public async Task<List<CleanupAuditEntry>> AuditAsync(CleanupAuditAction action)
    {
        await using var db = await Host.ContextAsync();
        return await db.CleanupAuditEntries.AsNoTracking().Where(a => a.Action == action).ToListAsync(Ct);
    }

    public async Task SetRemoveEntryAsync(Guid instanceId)
    {
        await using var db = await Host.ContextAsync();
        var instance = await db.ExternalServices.SingleAsync(a => a.Id == instanceId, Ct);
        instance.Settings = ArrRows.WithRemoveEntry(instance.Settings);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Schreibende Anfragen in Reihenfolge, z. B. <c>sonarr DELETE /api/v3/episodefile/411</c>.</summary>
    public List<string> Writes() => [.. Arr.Log.Where(r => r.Method != HttpMethod.Get).Select(r => r.ToString())];

    /// <summary>Writing requests with their host, e.g. <c>DELETE radarr4k.test/api/v3/moviefile/611</c>.</summary>
    public List<string> WritesWithHost() => [.. Arr.Log.Where(r => r.Method != HttpMethod.Get).Select(r => r.WithHost)];

    /// <summary>Every request with its host, in order.</summary>
    public List<string> Requests() => [.. Arr.Log.Select(r => r.WithHost)];

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>Job-Art ohne Wirkung (Scan, Metadaten-Abruf), damit im Test nur die Lösch-Regeln Dateien und Items ändern.</summary>
internal sealed class NoJob(string kind) : IJobHandler
{
    public string Kind => kind;

    public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Wirft an einer Stelle wie ein Absturz; davor oder danach die echte Aktion.</summary>
internal sealed class CrashingAction(ICleanupAction inner, Func<CleanupExecution, CleanupStepResult?, bool> crash) : ICleanupAction
{
    public CleanupAction Action => inner.Action;

    public Task<string?> CheckArmAsync(CleanupArmContext context, CancellationToken cancellationToken) => inner.CheckArmAsync(context, cancellationToken);

    public Task<CleanupPlan> PrepareAsync(CleanupExecution execution, CancellationToken cancellationToken) => inner.PrepareAsync(execution, cancellationToken);

    public async Task<CleanupStepResult> ExecuteStepAsync(CleanupExecution execution, CleanupPlan plan, CancellationToken cancellationToken)
    {
        if (crash(execution, null))
            throw new IOException("power cut before the step");
        var result = await inner.ExecuteStepAsync(execution, plan, cancellationToken);
        if (crash(execution, result))
            throw new IOException("power cut before the commit");
        return result;
    }
}

/// <summary>
/// Ausstiegskriterium M4 (D20) auf dem Request-Protokoll: nie <c>DELETE /movie/{id}</c> oder <c>/series/{id}</c> mit
/// <c>deleteFiles=true</c> oder ohne <c>deleteFiles=false</c>, nie <c>moveFiles=true</c> (Review N-8).
/// </summary>
internal static class ArrD20
{
    public static void AssertNeverDeletesEntriesWithFiles(IEnumerable<ArrRequest> log)
    {
        foreach (var request in log)
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.Query);
            var entry = System.Text.RegularExpressions.Regex.IsMatch(request.Path, "^/api/v3/(movie|series)/[0-9]+$");
            if (entry && request.Method == HttpMethod.Delete)
                Assert.True(query.GetValues("deleteFiles") is ["false"], $"D20 violated: {request}");
            Assert.False(string.Equals(query["moveFiles"], "true", StringComparison.OrdinalIgnoreCase), $"moveFiles=true sent: {request}");
            Assert.False(request.Path.StartsWith("/api/v3/movie", StringComparison.Ordinal) && request.Method == HttpMethod.Delete && !entry
                && !request.Path.StartsWith("/api/v3/moviefile/", StringComparison.Ordinal), $"Unexpected delete: {request}");
        }
    }
}
