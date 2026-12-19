using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Scanning;

/// <summary>ffprobe-Ersatz: zählt Aufrufe, liefert eine feste Analyse (Video + deutsche Tonspur).</summary>
internal sealed class FakeProbe : IMediaProbe
{
    public ConcurrentQueue<string> Probed { get; } = new();

    /// <summary>Gesetzt: liefert die Analyse statt der festen (Tests für <c>stream-details</c>).</summary>
    public Func<string, ProbeResult?>? Override { get; set; }

    public Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        Probed.Enqueue(path);
        if (Override is { } custom)
            return Task.FromResult(custom(path));
        return Task.FromResult<ProbeResult?>(new ProbeResult("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
        [
            new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, Width: 1920, Height: 1080),
            new ProbedStream(1, MediaStreamType.Audio, "aac", "ger", "Deutsch", 2, true, false),
        ]));
    }
}

/// <summary>
/// *arr-<c>dateAdded</c>-Ersatz: records each lookup by content kind with its folders, one per scan. Like
/// <c>ArrDateAdded</c> it answers nothing for a content kind without an instance (<see cref="Served"/>).
/// </summary>
internal sealed class FakeArrDates : IArrDateAdded
{
    public ConcurrentDictionary<string, DateTimeOffset> Dates { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<ContentKind, bool> Served { get; } = new();

    public ConcurrentQueue<(ContentKind Content, string[] Folders)> Calls { get; } = new();

    public Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(
        ContentKind content, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
    {
        Calls.Enqueue((content, [.. libraryFolders]));
        if (!Served.ContainsKey(content))
            return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal));
        return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(new Dictionary<string, DateTimeOffset>(
            Dates.Where(d => libraryFolders.Any(f => d.Key.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.Ordinal))),
            StringComparer.Ordinal));
    }
}

/// <summary>Echter Host mit Fake-Uhr, Fake-ffprobe und ohne Watcher. Scans laufen direkt über <see cref="LibraryScanner"/>.</summary>
internal sealed class ScanHarness : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly TestDatabase _db;
    private readonly IDisposable _subscription;
    private readonly IDisposable _removedSubscription;

    private ScanHarness(TestDatabase db, TestHost host, FakeTimeProvider time, FakeProbe probe, FakeArrDates arr)
    {
        _db = db;
        Host = host;
        Time = time;
        Probe = probe;
        Arr = arr;
        _subscription = host.Services.GetRequiredService<IEventBus>().Subscribe<ItemsScanned>(Scanned.Enqueue);
        _removedSubscription = host.Services.GetRequiredService<IEventBus>().Subscribe<ItemsRemoved>(Removed.Enqueue);
    }

    public TestHost Host { get; }

    public FakeTimeProvider Time { get; }

    public FakeProbe Probe { get; }

    public FakeArrDates Arr { get; }

    public ConcurrentQueue<ItemsScanned> Scanned { get; } = new();

    public ConcurrentQueue<ItemsRemoved> Removed { get; } = new();

    public string Media => Path.Combine(_db.Root, "media");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ScanHarness> StartAsync(DatabaseKind kind, PostgresFixture postgres, params (string Key, string? Value)[] settings)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var time = new FakeTimeProvider(Start);
        var probe = new FakeProbe();
        var arr = new FakeArrDates();
        var host = await db.StartHostAsync(s =>
        {
            s.AddTestAuth();
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton<IMediaProbe>(probe);
            s.AddSingleton<IArrDateAdded>(arr);
        }, Ct, [("Library:FileWatcher", "false"), .. settings]);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        return new ScanHarness(db, host, time, probe, arr);
    }

    public async Task<SnugshelfDbContext> ContextAsync() =>
        await Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

    public StreamDetailsRecovery StreamDetailsRecovery =>
        Host.Services.GetServices<IModuleJobRecovery>().OfType<StreamDetailsRecovery>().Single();

    /// <summary>Runs the stream-details recovery and waits up to 30 s for its job to end.</summary>
    public async Task<Job> RunStreamDetailsRecoveryAndWaitAsync()
    {
        await StreamDetailsRecovery.RecoverAsync(Host.Services.GetRequiredService<IJobScheduler>(), Ct);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var db = await ContextAsync();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.StreamDetails, Ct);
            if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"stream-details stayed {job.State}");
            await Task.Delay(20, Ct);
        }
    }

    public string Folder(string name)
    {
        var path = Path.Combine(Media, name);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Legt eine Datei an (Inhalt bestimmt die Größe) und setzt ihre MTime.</summary>
    public static string Write(string folder, string relative, string content = "video", DateTimeOffset? mtime = null)
    {
        var path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, (mtime ?? new DateTimeOffset(2019, 3, 14, 21, 7, 0, TimeSpan.Zero)).UtcDateTime);
        return path;
    }

    public async Task<Library> CreateLibraryAsync(string type, params string[] folders)
    {
        await using var db = await ContextAsync();
        var library = new Library { Name = "lib-" + Guid.NewGuid().ToString("N")[..6], Type = type, CreatedAt = Time.GetUtcNow() };
        foreach (var folder in folders)
            library.Folders.Add(new LibraryFolder { Path = folder });
        db.Libraries.Add(library);
        await db.SaveChangesAsync(Ct);
        return library;
    }

    public Task<ScanSummary> ScanAsync(Guid libraryId, params string[] folders) =>
        Host.Services.GetRequiredService<LibraryScanner>().RunAsync(libraryId,
            new ScanJobParameters(folders.Length == 0 ? null : folders, ScanTriggers.Manual), _ => { }, Ct);

    public async ValueTask DisposeAsync()
    {
        _subscription.Dispose();
        _removedSubscription.Dispose();
        await Host.DisposeAsync();
        _db.Dispose();
    }
}
