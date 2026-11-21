using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Api;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>
/// Aufbau der Tests zum Zusammenführen beim Match (D67): echter Host mit Fake-Uhr, <see cref="FakeProbe"/> und ohne
/// Watcher. Scans laufen direkt über den <see cref="LibraryScanner"/>, danach wartet <see cref="ScanAsync"/>, bis die
/// vom Scan eingestellten <c>metadata-refresh</c> durch sind. Eigene Items legen <see cref="AddItemAsync"/> immer mit
/// <c>CreatedAt</c> an (sonst <c>0001-01-01</c>, gilt als außerhalb des Umzugsfensters).
/// </summary>
internal sealed class ReactivationHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly TestDatabase _db;
    private readonly List<IDisposable> _subscriptions = [];

    private ReactivationHarness(TestDatabase db, TestHost host, FakeTimeProvider time)
    {
        _db = db;
        Host = host;
        Time = time;
        Client = host.CreateClient();
        var bus = host.Services.GetRequiredService<IEventBus>();
        _subscriptions.Add(bus.Subscribe<ItemIdentityChanged>(Identity.Enqueue));
        _subscriptions.Add(bus.Subscribe<ItemsRemoved>(Removed.Enqueue));
    }

    public TestHost Host { get; }

    public FakeTimeProvider Time { get; }

    public HttpClient Client { get; }

    public Guid AdminId { get; } = Guid.CreateVersion7();

    public ConcurrentQueue<ItemIdentityChanged> Identity { get; } = new();

    public ConcurrentQueue<ItemsRemoved> Removed { get; } = new();

    public string Media => Path.Combine(_db.Root, "media");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ReactivationHarness> StartAsync(
        DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null, params (string Key, string? Value)[] settings)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var time = new FakeTimeProvider(Start);
        var host = await db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            services?.Invoke(s);
        }, Ct, [("Library:FileWatcher", "false"), .. settings]);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        var harness = new ReactivationHarness(db, host, time);
        await using var context = await harness.ContextAsync();
        context.Users.Add(new User { Id = harness.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = time.GetUtcNow() });
        await context.SaveChangesAsync(Ct);
        return harness;
    }

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public string Folder(string name)
    {
        var path = Path.Combine(Media, name);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Eine Videodatei, optional mit NFO daneben (<c>&lt;stem&gt;.nfo</c> bzw. bei Serien <c>tvshow.nfo</c> von Hand).</summary>
    public static string Write(string folder, string relative, string content = "video") => ScanHarness.Write(folder, relative, content);

    public static string MovieNfo(string title, params (string Type, string Value)[] ids) =>
        $"<movie><title>{title}</title>{string.Concat(ids.Select(i => $"<uniqueid type=\"{i.Type}\">{i.Value}</uniqueid>"))}</movie>";

    public static string ShowNfo(string title, string? mpaa, params (string Type, string Value)[] ids) =>
        $"<tvshow><title>{title}</title>{(mpaa is null ? "" : $"<mpaa>{mpaa}</mpaa>")}{string.Concat(ids.Select(i => $"<uniqueid type=\"{i.Type}\">{i.Value}</uniqueid>"))}</tvshow>";

    /// <summary>Film-Ordner mit Video und optional NFO, zurück der Ordner.</summary>
    public static string WriteMovie(string root, string folderName, string? nfo = null)
    {
        var path = Write(root, $"{folderName}/{folderName}.mkv");
        if (nfo is not null)
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, folderName + ".nfo"), nfo);
        return Path.GetDirectoryName(path)!;
    }

    public async Task<Library> CreateLibraryAsync(string type, string ratingCountry, params string[] folders)
    {
        await using var db = await ContextAsync();
        var library = new Library { Name = "lib-" + Guid.NewGuid().ToString("N")[..6], Type = type, CreatedAt = Time.GetUtcNow(), RatingCountry = ratingCountry };
        foreach (var folder in folders)
            library.Folders.Add(new LibraryFolder { Path = folder });
        db.Libraries.Add(library);
        await db.SaveChangesAsync(Ct);
        return library;
    }

    /// <summary>Scan und danach alle vom Scan eingestellten Refreshs.</summary>
    public async Task<ScanSummary> ScanAsync(Guid libraryId, params string[] folders)
    {
        var summary = await Host.Services.GetRequiredService<LibraryScanner>().RunAsync(libraryId,
            new ScanJobParameters(folders.Length == 0 ? null : folders, ScanTriggers.Manual), _ => { }, Ct);
        await WaitForIdleAsync(JobKinds.MetadataRefresh);
        return summary;
    }

    /// <summary>
    /// Wartet, bis kein Job der Art mehr wartet oder läuft, und das 300 ms lang: Der Abonnent von <c>ItemsScanned</c> stellt
    /// Jobs ohne <c>await</c> ein.
    /// </summary>
    public async Task WaitForIdleAsync(string kind)
    {
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        var idleSince = DateTime.MaxValue;
        while (true)
        {
            await using (var context = await ContextAsync())
            {
                var busy = await context.Jobs.AnyAsync(j => j.Kind == kind && (j.State == JobState.Queued || j.State == JobState.Running), Ct);
                if (busy)
                    idleSince = DateTime.MaxValue;
                else if (idleSince == DateTime.MaxValue)
                    idleSince = DateTime.UtcNow;
                if (!busy && DateTime.UtcNow - idleSince > TimeSpan.FromMilliseconds(300))
                    return;
            }
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Jobs {kind} still active\n{Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null)
    {
        var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = TestAuth.Admin(AdminId);
        return Client.SendAsync(request, Ct);
    }

    /// <summary><c>POST /items/{id}/refresh</c> und warten, zurück der Job.</summary>
    public async Task<Job> RefreshAsync(Guid itemId, params JobState[] states)
    {
        var response = await SendAsync(HttpMethod.Post, $"/items/{itemId}/refresh");
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        return await WaitForJobAsync((await response.Content.ReadFromJsonAsync<JobAccepted>(ItemHost.Json, Ct))!.JobId, states);
    }

    /// <summary><c>POST /items/{id}/match</c> und auf den Refresh warten.</summary>
    public async Task<Job> MatchAsync(Guid itemId, string provider, string value)
    {
        var response = await SendAsync(HttpMethod.Post, $"/items/{itemId}/match", new { provider, value });
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        return await WaitForJobAsync((await response.Content.ReadFromJsonAsync<JobAccepted>(ItemHost.Json, Ct))!.JobId);
    }

    public async Task<Job> WaitForJobAsync(Guid id, params JobState[] states)
    {
        if (states.Length == 0)
            states = [JobState.Succeeded];
        var deadline = DateTime.UtcNow + ItemHost.Wait;
        while (true)
        {
            await using var context = await ContextAsync();
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
            if (states.Contains(job.State))
                return job;
            if (job.State is JobState.Failed or JobState.Succeeded or JobState.Interrupted || DateTime.UtcNow > deadline)
                Assert.Fail($"Job {job.Kind} {id} is {job.State} ({job.Error}), expected {string.Join("/", states)}\n{Host.Messages}");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Items der obersten Ebene der Bibliothek, nach Anlage.</summary>
    public async Task<List<Item>> TopsAsync(Guid libraryId)
    {
        await using var db = await ContextAsync();
        return await db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.ParentId == null).OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).ToListAsync(Ct);
    }

    public async Task<Item?> ItemAsync(Guid id)
    {
        await using var db = await ContextAsync();
        return await db.Items.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, Ct);
    }

    public async Task<List<Item>> ChildrenAsync(Guid parentId)
    {
        await using var db = await ContextAsync();
        return await db.Items.AsNoTracking().Where(i => i.ParentId == parentId).OrderBy(i => i.IndexNumber).ToListAsync(Ct);
    }

    public async Task<List<string>> FilesAsync(Guid itemId)
    {
        await using var db = await ContextAsync();
        return await db.MediaFiles.AsNoTracking().Where(f => db.MediaVersions.Any(v => v.Id == f.MediaVersionId && v.ItemId == itemId))
            .OrderBy(f => f.Path).Select(f => f.Path).ToListAsync(Ct);
    }

    public async Task<Dictionary<string, string>> IdsAsync(Guid itemId)
    {
        await using var db = await ContextAsync();
        return await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == itemId).ToDictionaryAsync(e => e.Provider, e => e.Value, Ct);
    }

    public async Task<List<AdminNotice>> NoticesAsync(string code)
    {
        await using var db = await ContextAsync();
        return await db.AdminNotices.AsNoTracking().Where(n => n.Code == code).ToListAsync(Ct);
    }

    /// <summary>Das jüngste <c>metadata-refresh</c>.</summary>
    public async Task<Job> LastRefreshAsync()
    {
        await using var db = await ContextAsync();
        return (await db.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.MetadataRefresh).ToListAsync(Ct)).OrderBy(j => j.CreatedAt).ThenBy(j => j.Id).Last();
    }

    /// <summary>
    /// Ein Item wie vom Scanner, immer mit <c>CreatedAt</c> (Standard: jetzt), optional mit Datei und externen IDs.
    /// <paramref name="missingSince"/> setzt die Datei auf fehlend.
    /// </summary>
    public async Task<Item> AddItemAsync(Guid libraryId, ItemKind kind, string title, DateTimeOffset? createdAt = null, DateTimeOffset? removedAt = null,
        string? file = null, Guid? folderId = null, DateTimeOffset? missingSince = null, Guid? parentId = null, int? index = null,
        params (string Provider, string Value)[] ids)
    {
        var now = Time.GetUtcNow();
        var item = new Item
        {
            LibraryId = libraryId, ParentId = parentId, Kind = kind, Title = title, SortTitle = title, IndexNumber = index,
            AddedAt = createdAt ?? now, CreatedAt = createdAt ?? now, UpdatedAt = now, RemovedAt = removedAt,
        };
        await using var context = await ContextAsync();
        context.Items.Add(item);
        foreach (var (provider, value) in ids)
            context.ExternalIds.Add(new ExternalId { ItemId = item.Id, Provider = provider, Value = value });
        if (file is not null)
        {
            var version = new MediaVersion { ItemId = item.Id };
            context.AddRange(version, new MediaFile { MediaVersionId = version.Id, Path = file, MTime = now, Size = 1, LibraryFolderId = folderId, MissingSince = missingSince });
        }
        await context.SaveChangesAsync(Ct);
        return item;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        Client.Dispose();
        await Host.DisposeAsync();
        _db.Dispose();
    }
}

/// <summary>Teilnehmer nur für Tests: zeichnet <see cref="ItemMerge"/> auf, verlangt <c>cleanup-run</c>, lehnt ab oder scheitert auf Wunsch.</summary>
internal sealed class TestMergeParticipant(IJobLock locks) : IItemMergeParticipant
{
    public const string RefusedCode = "test.merge_refused";

    public ConcurrentQueue<ItemMerge> Applied { get; } = new();

    public ConcurrentQueue<ItemMerge> Asked { get; } = new();

    /// <summary>War <c>cleanup-run</c> in <see cref="ApplyAsync"/> belegt (vom Aufrufer gehalten)?</summary>
    public bool? LockHeldDuringApply { get; private set; }

    public bool Refuse { get; set; }

    /// <summary>Fügt eine Zeile mit fremdem FK ein, damit das Speichern scheitert.</summary>
    public bool Break { get; set; }

    public string Module => "test";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        Asked.Enqueue(merge);
        return Task.FromResult<IReadOnlyList<string>>([JobLockKeys.CleanupRun]);
    }

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult(Refuse ? new PurgeRefusal(RefusedCode, "Refused by the test.") : null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var probe = await locks.TryAcquireAsync(JobLockKeys.CleanupRun, cancellationToken);
        LockHeldDuringApply = probe is null;
        if (probe is not null)
            await probe.DisposeAsync();
        Applied.Enqueue(merge);
        if (Break)
            db.ExternalIds.Add(new ExternalId { ItemId = Guid.CreateVersion7(), Provider = "test", Value = "broken" });
        return new PurgeCounters { ["test.merged"] = merge.Pairs.Count };
    }
}

/// <summary>Sichtbarkeits-Cache mit Aufzeichnung von <see cref="InvalidateItems"/>, sonst der echte.</summary>
internal sealed class RecordingVisibilityCache(ItemVisibilityCache inner) : IItemVisibilityCache
{
    public ConcurrentQueue<Guid> Invalidated { get; } = new();

    public ValueTask<ItemViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken) => inner.GetViewerAsync(userId, cancellationToken);

    public ItemViewer? GetViewer(Guid userId) => inner.GetViewer(userId);

    public ValueTask<bool> CanSeeItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken) => inner.CanSeeItemAsync(userId, itemId, cancellationToken);

    public void InvalidateUser(Guid userId) => inner.InvalidateUser(userId);

    public void InvalidateItems(IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        foreach (var id in itemIds)
            Invalidated.Enqueue(id);
        inner.InvalidateItems(itemIds);
    }

    public void InvalidateAll() => inner.InvalidateAll();

    /// <summary>Registriert den aufzeichnenden Cache vor dem echten, abrufen nach dem Start über <see cref="From"/>.</summary>
    public static void Use(IServiceCollection services)
    {
        services.AddSingleton<ItemVisibilityCache>();
        services.AddSingleton<IItemVisibilityCache>(sp => new RecordingVisibilityCache(sp.GetRequiredService<ItemVisibilityCache>()));
    }

    public static RecordingVisibilityCache From(TestHost host) => (RecordingVisibilityCache)host.Services.GetRequiredService<IItemVisibilityCache>();
}
