using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Auth;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Benchmark 1 (ROADMAP M1, Kriterium „ohne <c>SQLITE_BUSY</c>“): Vollscan von 50.000 echten, leeren Dateien als Job über den
/// echten Scheduler, danach die <c>metadata-refresh</c>-Jobs gegen ein langsames TMDB (300 ms je Aufruf, 200 ms je Bild).
/// Die ganze Zeit schreiben 10 Ströme je Sekunde, in zwei Varianten:
/// <list type="bullet">
/// <item><b>B1</b> (synthetisch, M1): je eine kurze Transaktion (<c>Job.Progress</c>, <c>User.LastActivityAt</c>,
/// <c>Device.LastSeenAt</c> per <c>ExecuteUpdate</c> wie <c>ActivityBuffer.FlushAsync</c>), je mit eigenem Kontext aus der
/// Fabrik des Hosts. Nicht über Scheduler oder <c>ActivityBuffer</c>: Der Scheduler führt höchstens 4 Jobs aus, der Puffer
/// schreibt je User einmal je Stunde.</item>
/// <item><b>B1-p</b> (Nachzug M3): 10 echte Wiedergabe-Sessions (<c>decide</c> auf je eine Folge, eigenes Device), jede meldet
/// je Sekunde <c>POST /sessions/{id}/progress</c> über HTTP, also Session-Register mit Schreibpuffer
/// (<c>IPlaybackWriteBuffer</c>, Flush alle 30 s), <c>ProgressSink</c> (<c>UserItemState</c> je Meldung, D84) und Anmeldung
/// samt <c>ActivityBuffer</c>. Ein Player meldet alle 10 s, die Last ist also zehnmal so hoch wie bei 10 echten Zuschauern
/// und gleich der von B1. Position ab 130 s (erste Meldung = Anspielen mit Neuaufbau von <c>PlayCount</c>), je Meldung 1 s
/// weiter, Folgen mit 45 min bleiben unter der Gesehen-Schwelle.</item>
/// </list>
/// Ergebnis pro Phase (Scan bzw. Refresh), ein rotes Ergebnis ist ein Befund (ROADMAP M1 „Bei der Umsetzung klären“).
/// Postgres nur als Vergleich mit <c>SNUGSHELF_BENCHMARK_COMPARE=1</c>.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class ScanWritersBenchmark(PostgresFixture postgres)
{
    // 100 Serien × 10 Staffeln × 50 Folgen = 50.000 Dateien. Je Serie 12 TMDB-Aufrufe und 11 Poster, also ~5,8 s in einer
    // Refresh-Transaktion (R-H1). Mit 1.000 kleinen Serien dauerte allein der Refresh fast eine Stunde.
    private const int Shows = 100;
    private const int Seasons = 10;
    private const int Episodes = 50;
    private const int Writers = 10;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Deadline = TimeSpan.FromHours(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class WriterStats
    {
        public ConcurrentQueue<(int Phase, double Ms, bool First)> Latencies { get; } = new();

        public int[] Busy { get; } = new int[2];

        public int[] Other { get; } = new int[2];

        public ConcurrentQueue<string> Errors { get; } = new();
    }

    /// <summary>Ein Schreibvorgang des Stroms mit dieser Nummer (Fehler als Ausnahme, gezählt in <see cref="WriteAsync"/>).</summary>
    private delegate Task Write(int writer);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_scan_of_50000_files_with_10_writers(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        Assert.SkipWhen(kind == DatabaseKind.Postgres && !Bench.Compare, "Criterion is SQLite, Postgres only with SNUGSHELF_BENCHMARK_COMPARE=1.");
        await RunAsync(kind, "B1", SyntheticWritersAsync);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Full_scan_of_50000_files_with_10_playback_sessions(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        Assert.SkipWhen(kind == DatabaseKind.Postgres && !Bench.Compare, "Criterion is SQLite, Postgres only with SNUGSHELF_BENCHMARK_COMPARE=1.");
        await RunAsync(kind, "B1-p", PlaybackSessionsAsync);
    }

    private async Task RunAsync(DatabaseKind kind, string label, Func<AuthHost, Task<Write>> prepare)
    {
        var tmdb = new SlowTmdb(TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(200), Episodes);
        await using var host = await AuthHost.StartWithSystemClockAsync(kind, postgres, Ct, s =>
        {
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            tmdb.Use(s);
        }, ("Library:FileWatcher", "false"), ("Http:RateLimits:Api:PermitLimit", "1000000"));
        var contexts = host.Service<IDbContextFactory<SnugshelfDbContext>>();

        var root = Path.Combine(host.Database.Root, "media", "bench-shows");
        Directory.CreateDirectory(root);
        var setup = Stopwatch.StartNew();
        var files = BenchMedia.WriteShows(root, Shows, Seasons, Episodes);
        var library = new Library { Name = "bench", Type = VideoTypeNames.Shows, CreatedAt = DateTimeOffset.UtcNow };
        library.Folders.Add(new LibraryFolder { Path = root });
        await using (var context = await contexts.CreateDbContextAsync(Ct))
        {
            context.Libraries.Add(library);
            await context.SaveChangesAsync(Ct);
        }
        var write = await prepare(host);
        setup.Stop();

        var phase = 0;
        var stats = new WriterStats();
        using var stop = new CancellationTokenSource();
        var writers = Enumerable.Range(0, Writers).Select(n => Task.Run(() => WriteAsync(write, n, () => Volatile.Read(ref phase), stats, stop.Token))).ToList();

        var scheduler = host.Service<IJobScheduler>();
        var total = Stopwatch.StartNew();
        var scan = await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.Scan, JobTargetTypes.Library, library.Id, new ScanJobParameters()), Ct);
        var scanJob = await WaitForJobAsync(contexts, scan.JobId);
        var scanTime = total.Elapsed;
        var scanEnd = DateTimeOffset.UtcNow;
        Volatile.Write(ref phase, 1);
        // Der letzte ItemsScanned stellt seinen Refresh nach dem Commit ein, kurz warten, dann bis nichts mehr wartet oder läuft.
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        await WaitForIdleAsync(contexts, JobKinds.MetadataRefresh);
        // Befund B1-a (ROADMAP M1): Der Refresh nach dem Scan scheitert unter SQLite mit 50.000 IDs („too many SQL variables“).
        // Dann misst ein Refresh der ganzen Bibliothek (ohne Item-Liste, wie „Bibliothek aktualisieren“) die Phase.
        var fallback = false;
        await using (var context = await contexts.CreateDbContextAsync(Ct))
            fallback = await context.Jobs.AnyAsync(j => j.Kind == JobKinds.MetadataRefresh && j.State != JobState.Succeeded, Ct);
        if (fallback)
        {
            await scheduler.EnqueueAsync(JobRequest.Create(JobKinds.MetadataRefresh, JobTargetTypes.Library, library.Id, new MetadataRefreshJobParameters()), Ct);
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            await WaitForIdleAsync(contexts, JobKinds.MetadataRefresh);
        }
        var refreshTime = total.Elapsed - scanTime;
        await stop.CancelAsync();
        await Task.WhenAll(writers);

        List<Job> refreshJobs;
        int items;
        await using (var context = await contexts.CreateDbContextAsync(Ct))
        {
            refreshJobs = await context.Jobs.AsNoTracking().Where(j => j.Kind == JobKinds.MetadataRefresh).ToListAsync(Ct);
            items = await context.Items.CountAsync(i => i.LibraryId == library.Id, Ct);
        }
        var busyLogs = host.Host.Logs.Events.Where(e => Bench.IsBusy(e.Exception)).ToList();
        var logsInScan = busyLogs.Count(e => e.Timestamp <= scanEnd);
        var all = stats.Latencies.ToList();
        string Phase(int p, string name)
        {
            var ms = all.Where(l => l.Phase == p).Select(l => l.Ms).ToList();
            return $"{name}: writes {ms.Count}, p95 {Bench.Ms(Bench.Percentile(ms, 95))}, max {Bench.Ms(ms.DefaultIfEmpty().Max())}, "
                + $"> 1 s {ms.Count(v => v > 1000)}, SQLITE_BUSY writers {stats.Busy[p]}, other errors {stats.Other[p]}, "
                + $"BUSY in logs {(p == 0 ? logsInScan : busyLogs.Count - logsInScan)}";
        }
        var perWriter = all.Count / Writers;
        await Bench.ReportAsync($"{label} {kind}: {files} files, {items} items (setup {Bench.S(setup.Elapsed)}), scan job {scanJob.State} in {Bench.S(scanTime)}, "
            + $"refresh {refreshJobs.Count} jobs ({refreshJobs.Count(j => j.State == JobState.Succeeded)} succeeded{(fallback ? ", last one for the whole library after B1-a" : "")}) "
            + $"in {Bench.S(refreshTime)}, "
            + $"TMDB {tmdb.ApiCalls} calls à {Bench.Ms(tmdb.ApiDelay.TotalMilliseconds)}, {tmdb.Downloads} images à {Bench.Ms(tmdb.ImageDelay.TotalMilliseconds)}, "
            + $"{Writers} writers × ~{perWriter} writes");
        await Bench.ReportAsync($"{label} {kind} {Phase(0, "scan")}");
        await Bench.ReportAsync($"{label} {kind} {Phase(1, "refresh")}");
        var firsts = all.Where(l => l.First).Select(l => l.Ms).ToList();
        await Bench.ReportAsync($"{label} {kind} first write per writer (cold): max {Bench.Ms(firsts.DefaultIfEmpty().Max())}");
        foreach (var error in stats.Errors.Take(3))
            await Bench.ReportAsync($"{label} {kind} first errors: {error}");
        foreach (var failed in refreshJobs.Where(j => j.State != JobState.Succeeded).Take(3))
            await Bench.ReportAsync($"{label} {kind} refresh {failed.State}: {failed.Error}");

        Assert.Equal(JobState.Succeeded, scanJob.State);
        Assert.Equal(files + Shows * Seasons + Shows, items);
        Assert.True(stats.Busy[0] + stats.Busy[1] == 0, $"SQLITE_BUSY in writers: scan {stats.Busy[0]}, refresh {stats.Busy[1]}");
        Assert.True(stats.Other[0] + stats.Other[1] == 0, $"Failed writes: scan {stats.Other[0]}, refresh {stats.Other[1]}, first: {stats.Errors.FirstOrDefault()}");
        Assert.True(busyLogs.Count == 0, $"SQLITE_BUSY in logs: {busyLogs.Count}, first: {busyLogs.FirstOrDefault()?.Exception?.Message}");
        Assert.False(fallback, "metadata-refresh after the scan failed (B1-a), see the report.");
    }

    /// <summary>B1: je Strom ein User, ein Device und eine Job-Zeile, geschrieben per <c>ExecuteUpdate</c>.</summary>
    private static async Task<Write> SyntheticWritersAsync(AuthHost host)
    {
        var contexts = host.Service<IDbContextFactory<SnugshelfDbContext>>();
        var targets = new List<(Guid Job, Guid User, Guid Device)>();
        await using (var context = await contexts.CreateDbContextAsync(Ct))
        {
            for (var n = 0; n < Writers; n++)
            {
                var now = DateTimeOffset.UtcNow;
                var user = new User { Name = $"stream{n}", NameKey = $"stream{n}", Role = UserRole.User, CreatedAt = now };
                var device = new Device { UserId = user.Id, Name = $"player{n}", Platform = "test", CreatedAt = now, LastSeenAt = now };
                // Eigene Zeile je Strom, ohne Scheduler (vorhandene Art ohne Handler in M1).
                var job = new Job { Kind = JobKinds.RebuildPlayCounts, State = JobState.Running, CreatedAt = now, StartedAt = now, Progress = 0 };
                context.AddRange(user, device, job);
                targets.Add((job.Id, user.Id, device.Id));
            }
            await context.SaveChangesAsync(Ct);
        }
        var progress = new double[Writers];
        return async n =>
        {
            var target = targets[n];
            var value = progress[n] = Math.Min(1, progress[n] + 0.001);
            var now = SnugshelfDbContext.TruncateToMicroseconds(DateTimeOffset.UtcNow);
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
            await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
            await db.Jobs.Where(j => j.Id == target.Job).ExecuteUpdateAsync(s => s.SetProperty(j => j.Progress, value), CancellationToken.None);
            await db.Users.Where(u => u.Id == target.User && (u.LastActivityAt == null || u.LastActivityAt < now))
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LastActivityAt, now), CancellationToken.None);
            await db.Devices.Where(d => d.Id == target.Device && d.LastSeenAt < now)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, now), CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        };
    }

    /// <summary>B1-p: Admin mit 10 Devices, je eine Session auf eine eigene Folge, Meldungen über HTTP.</summary>
    private static async Task<Write> PlaybackSessionsAsync(AuthHost host)
    {
        await host.CreateUserAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, UserRole.Admin, Ct);
        var admin = await host.LoginAsync(PlaybackHarness.AdminName, PlaybackHarness.AdminPassword, Ct);
        var show = await PlaybackHarness.AddShowAsync(host, admin, [Writers], Ct);
        var sessions = new List<(AuthTokens Tokens, Guid SessionId)>();
        for (var n = 0; n < Writers; n++)
        {
            var tokens = n == 0 ? admin : await PlaybackHarness.NewDeviceAsync(host, PlaybackHarness.AdminName, Ct);
            sessions.Add((tokens, (await PlaybackHarness.DecideAsync(host, tokens, show.Episodes[n].ItemId, Ct)).SessionId));
        }
        var positions = Enumerable.Repeat(TimeSpan.FromSeconds(130).Ticks, Writers).ToArray();
        return async n =>
        {
            var (tokens, sessionId) = sessions[n];
            var position = positions[n];
            positions[n] += Tick.Ticks;
            using var response = await PlaybackHarness.ProgressAsync(host, tokens, sessionId, position, paused: false, CancellationToken.None);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException($"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(CancellationToken.None)}");
        };
    }

    /// <summary>Ein Strom: jede Sekunde ein Schreibvorgang, Latenz und Fehler je Phase.</summary>
    private static async Task WriteAsync(Write write, int index, Func<int> phase, WriterStats stats, CancellationToken stop)
    {
        // Versetzt starten, sonst schreiben alle zehn in derselben Millisekunde.
        await Task.Delay(TimeSpan.FromMilliseconds(100 * index), CancellationToken.None);
        var first = true;
        while (!stop.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            var current = phase();
            try
            {
                await write(index);
            }
#pragma warning disable CA1031 // Jeder Fehler eines Stroms wird gezählt, der Strom schreibt weiter.
            catch (Exception e)
#pragma warning restore CA1031
            {
                if (Bench.IsBusy(e))
                    Interlocked.Increment(ref stats.Busy[current]);
                else
                    Interlocked.Increment(ref stats.Other[current]);
                stats.Errors.Enqueue($"{e.GetType().Name}: {e.Message}");
            }
            var elapsed = Stopwatch.GetElapsedTime(started);
            stats.Latencies.Enqueue((current, elapsed.TotalMilliseconds, first));
            first = false;
            if (elapsed < Tick)
            {
                try
                {
                    await Task.Delay(Tick - elapsed, stop);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private static async Task<Job> WaitForJobAsync(IDbContextFactory<SnugshelfDbContext> contexts, Guid id)
    {
        var deadline = DateTime.UtcNow + Deadline;
        while (true)
        {
            await using (var db = await contexts.CreateDbContextAsync(Ct))
            {
                var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id, Ct);
                if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                    return job;
                if (DateTime.UtcNow > deadline)
                    Assert.Fail($"Job {job.Kind} {id} still {job.State} after {Deadline}.");
            }
            await Task.Delay(250, Ct);
        }
    }

    private static async Task WaitForIdleAsync(IDbContextFactory<SnugshelfDbContext> contexts, string kind)
    {
        var deadline = DateTime.UtcNow + Deadline;
        while (true)
        {
            await using (var db = await contexts.CreateDbContextAsync(Ct))
            {
                if (!await db.Jobs.AnyAsync(j => j.Kind == kind && (j.State == JobState.Queued || j.State == JobState.Running), Ct))
                    return;
            }
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Jobs {kind} still active after {Deadline}.");
            await Task.Delay(500, Ct);
        }
    }
}
