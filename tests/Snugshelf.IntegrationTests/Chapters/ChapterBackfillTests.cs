using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.Scanning.Chapters;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Chapters;

/// <summary>The chapter phase of <c>stream-details</c>: backfill of files without <c>ChaptersProbedAt</c>, both providers.</summary>
public sealed class ChapterBackfillTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyList<ProbedChapter> Two =
    [
        new(0, 0, 3_000_000_000, "Opening"),
        new(1, 3_000_000_000, 25_200_000_000, null),
    ];

    /// <summary>Stream details complete, so a scanned file is no stream candidate.</summary>
    private static ProbeResult Full(IReadOnlyList<ProbedChapter>? chapters) =>
        new("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
            [new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, "High", 41, 8, 1920, 1080)],
            chapters);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Recovery_backfills_present_unchanged_files_once(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var b = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        var c = ScanHarness.Write(root, "C (2003)/C (2003).mkv");
        var d = ScanHarness.Write(root, "D (2004)/D (2004).mkv");
        var e = ScanHarness.Write(root, "E (2005)/E (2005).mkv");
        h.Probe.Override = path => Full(path == a ? Two : []);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        Assert.Equal(0, await StreamCandidatesAsync(h));
        File.Delete(e);
        await h.ScanAsync(library.Id);
        await ResetAsync(h);
        ScanHarness.Write(root, "D (2004)/D (2004).mkv", "changed video");
        h.Probe.Override = path => path == c ? null : Full(path == a ? Two : []);
        h.Probe.Probed.Clear();

        var job = await RunRecoveryAndWaitAsync(h);

        Assert.Equal(JobState.Succeeded, job.State);
        var result = JobResults.Read(job.Result)!;
        Assert.Equal(1, result["chapter-files"]);
        Assert.Equal(1, result["chapter-files-without"]);
        Assert.Equal(2, result["chapters"]);
        Assert.Equal(1, result["chapter-probe-failed"]);
        Assert.Equal(1, result["chapter-files-changed"]);
        Assert.Equal(0, result["chapter-probe-timeout"]);
        Assert.Equal(0, result["chapter-probe-unavailable"]);
        Assert.Equal(0, result["chapter-write-failed"]);
        Assert.Equal(0, result["streams-updated"]);
        Assert.Equal([a, b, c], h.Probe.Probed.Order(StringComparer.Ordinal));
        Assert.Equal(Values(Two), await ValuesAsync(h, a));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, a));
        foreach (var marked in new[] { b, c })
        {
            Assert.Empty(await ValuesAsync(h, marked));
            Assert.Equal(ScanHarness.Start, await MarkerAsync(h, marked));
        }
        foreach (var untouched in new[] { d, e })
        {
            Assert.Empty(await ValuesAsync(h, untouched));
            Assert.Null(await MarkerAsync(h, untouched));
        }

        await h.ScanAsync(library.Id);
        Assert.Equal(0, await ChapterCandidatesAsync(h));
        await Recovery(h).RecoverAsync(h.Host.Services.GetRequiredService<IJobScheduler>(), Ct);
        await using var check = await h.ContextAsync();
        Assert.Equal(1, await check.Jobs.CountAsync(j => j.Kind == JobKinds.StreamDetails, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_file_needing_both_phases_is_probed_twice_and_gets_both(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        await ResetAsync(h);
        Assert.Equal(1, await StreamCandidatesAsync(h));
        Assert.Equal(1, await ChapterCandidatesAsync(h));
        h.Probe.Override = _ => Full(Two);
        h.Probe.Probed.Clear();

        var job = await RunRecoveryAndWaitAsync(h);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal([a, a], h.Probe.Probed);
        var result = JobResults.Read(job.Result)!;
        Assert.Equal((1L, 1L, 2L), (result["streams-updated"], result["chapter-files"], result["chapters"]));
        await using var db = await h.ContextAsync();
        var video = await db.MediaStreams.SingleAsync(s => s.Type == MediaStreamType.Video, Ct);
        Assert.Equal(("High", 41, 8), (video.Profile, video.Level, video.BitDepth));
        Assert.Equal(Values(Two), await ValuesAsync(h, a));
        Assert.Equal(0, await ChapterCandidatesAsync(h));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_timed_out_file_stays_a_candidate(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var b = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        await ScanAndResetAsync(h, root);
        var probe = new ScriptedProbe((path, _) => path == a ? TimedOut : Ok(Two));

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal((1L, 1L, 2L, 2L), (result.ProbeTimedOut, result.FilesWithChapters, result.Chapters, result.Done));
        Assert.Null(await MarkerAsync(h, a));
        Assert.Empty(await ValuesAsync(h, a));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, b));
        Assert.Equal(Values(Two), await ValuesAsync(h, b));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_missing_ffprobe_ends_the_phase_and_counts_every_open_file(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        ScanHarness.Write(root, "C (2003)/C (2003).mkv");
        await ScanAndResetAsync(h, root);
        var probe = new ScriptedProbe((_, _) => new ProbeAttempt(ProbeStatus.Unavailable, null));

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal(3, result.ProbeUnavailable);
        Assert.Equal(3, result.Done);
        Assert.Single(probe.Calls);
        Assert.Equal(3, await ChapterCandidatesAsync(h));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Three_timeouts_in_a_row_skip_the_rest_of_that_library_only(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var slow = h.Folder("slow");
        var slowFiles = Enumerable.Range(1, 4).Select(i => ScanHarness.Write(slow, $"S{i} (200{i})/S{i} (200{i}).mkv")).ToList();
        var fast = h.Folder("fast");
        var fastFile = ScanHarness.Write(fast, "F (2010)/F (2010).mkv");
        await ScanAndResetAsync(h, slow);
        await ScanAndResetAsync(h, fast);
        var probe = new ScriptedProbe((path, _) => path == fastFile ? Ok([]) : TimedOut);

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal(3, probe.Calls.Count(p => p != fastFile));
        Assert.Equal(1, probe.Calls.Count(p => p == fastFile));
        Assert.Equal((4L, 1L, 5L), (result.ProbeTimedOut, result.FilesWithoutChapters, result.Done));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, fastFile));
        foreach (var file in slowFiles)
            Assert.Null(await MarkerAsync(h, file));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Any_other_status_resets_the_timeout_counter(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        for (var i = 1; i <= 5; i++)
            ScanHarness.Write(root, $"M{i} (200{i})/M{i} (200{i}).mkv");
        await ScanAndResetAsync(h, root);
        ProbeStatus[] sequence = [ProbeStatus.TimedOut, ProbeStatus.Ok, ProbeStatus.TimedOut, ProbeStatus.TimedOut, ProbeStatus.Ok];
        var probe = new ScriptedProbe((_, call) => sequence[call] == ProbeStatus.Ok ? Ok([]) : TimedOut);

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal(5, probe.Calls.Count);
        Assert.Equal((3L, 2L), (result.ProbeTimedOut, result.FilesWithoutChapters));
        Assert.Equal(3, await ChapterCandidatesAsync(h));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_file_marked_meanwhile_keeps_the_other_writers_rows(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        await ScanAndResetAsync(h, root);
        var probe = new ScriptedProbe((path, _) =>
        {
            using var db = h.Host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContext();
            var file = db.MediaFiles.Single(f => f.Path == path);
            file.ChaptersProbedAt = ScanHarness.Start;
            db.MediaChapters.Add(new MediaChapter { MediaFileId = file.Id, Index = 0, StartTicks = 0, EndTicks = 10_000_000, Title = "Other" });
            db.SaveChanges();
            return Ok(Two);
        });

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal(new (int, long, long, string?)[] { (0, 0, 10_000_000, "Other") }, await ValuesAsync(h, a));
        Assert.Equal(new ChapterBackfillResult(0, 0, 0, 0, 0, 0, 0, 0, 1), result);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_failed_write_is_rolled_back_and_the_run_continues(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var b = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        await ScanAndResetAsync(h, root);
        IReadOnlyList<ProbedChapter> duplicate = [new(0, 0, 10_000_000, null), new(0, 10_000_000, 20_000_000, null)];
        var probe = new ScriptedProbe((path, _) => Ok(path == a ? duplicate : Two));

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal((1L, 1L, 2L), (result.WriteFailed, result.FilesWithChapters, result.Chapters));
        Assert.Null(await MarkerAsync(h, a));
        Assert.Empty(await ValuesAsync(h, a));
        Assert.Equal(ScanHarness.Start, await MarkerAsync(h, b));
        Assert.Equal(Values(Two), await ValuesAsync(h, b));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_cancelled_run_is_completed_by_the_next_one_without_duplicates(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        var files = Enumerable.Range(1, 3).Select(i => ScanHarness.Write(root, $"M{i} (200{i})/M{i} (200{i}).mkv")).ToList();
        await ScanAndResetAsync(h, root);
        var probe = new ScriptedProbe((_, _) => Ok(Two));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Job(h, probe).RunAsync(_ => cancel.Cancel(), cancel.Token));

        var first = Assert.Single(probe.Calls);
        Assert.Equal(Values(Two), await ValuesAsync(h, first));
        Assert.Equal(2, await ChapterCandidatesAsync(h));

        var result = await Job(h, probe).RunAsync(_ => { }, Ct);

        Assert.Equal((2L, 4L), (result.FilesWithChapters, result.Chapters));
        Assert.Equal(0, await ChapterCandidatesAsync(h));
        foreach (var file in files)
            Assert.Equal(Values(Two), await ValuesAsync(h, file));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Files_of_a_library_being_deleted_are_no_candidates(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("movies");
        ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var library = await ScanAndResetAsync(h, root);
        Assert.Equal(1, await ChapterCandidatesAsync(h));
        await using (var db = await h.ContextAsync())
            await db.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, ScanHarness.Start), Ct);

        Assert.Equal(0, await ChapterCandidatesAsync(h));
        await Recovery(h).RecoverAsync(h.Host.Services.GetRequiredService<IJobScheduler>(), Ct);
        await using var check = await h.ContextAsync();
        Assert.Equal(0, await check.Jobs.CountAsync(j => j.Kind == JobKinds.StreamDetails, Ct));
    }

    private static readonly ProbeAttempt TimedOut = new(ProbeStatus.TimedOut, null);

    private static ProbeAttempt Ok(IReadOnlyList<ProbedChapter> chapters) => new(ProbeStatus.Ok, Full(chapters));

    private static async Task<Library> ScanAndResetAsync(ScanHarness h, string root)
    {
        h.Probe.Override = _ => Full([]);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        Assert.Equal(0, await StreamCandidatesAsync(h));
        await ResetAsync(h);
        return library;
    }

    private static async Task ResetAsync(ScanHarness h)
    {
        await using var db = await h.ContextAsync();
        await db.MediaChapters.ExecuteDeleteAsync(Ct);
        await db.MediaFiles.ExecuteUpdateAsync(u => u.SetProperty(f => f.ChaptersProbedAt, (DateTimeOffset?)null), Ct);
    }

    private static ChapterBackfillJob Job(ScanHarness h, IMediaProbe probe)
    {
        var services = h.Host.Services;
        return new ChapterBackfillJob(services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>(), probe,
            services.GetRequiredService<IJobLock>(), services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<ChapterBackfillJob>>());
    }

    private static IEnumerable<(int, long, long, string?)> Values(IEnumerable<ProbedChapter> chapters) =>
        chapters.Select(c => (c.Index, c.StartTicks, c.EndTicks, c.Title));

    private static async Task<List<(int, long, long, string?)>> ValuesAsync(ScanHarness h, string path)
    {
        await using var db = await h.ContextAsync();
        var fileId = (await db.MediaFiles.SingleAsync(f => f.Path == path, Ct)).Id;
        var rows = await db.MediaChapters.Where(c => c.MediaFileId == fileId).ToListAsync(Ct);
        return rows.OrderBy(c => c.Index).Select(c => (c.Index, c.StartTicks, c.EndTicks, c.Title)).ToList();
    }

    private static async Task<DateTimeOffset?> MarkerAsync(ScanHarness h, string path)
    {
        await using var db = await h.ContextAsync();
        return (await db.MediaFiles.SingleAsync(f => f.Path == path, Ct)).ChaptersProbedAt;
    }

    private static async Task<int> ChapterCandidatesAsync(ScanHarness h)
    {
        await using var db = await h.ContextAsync();
        return await ChapterCandidates.Query(db).CountAsync(Ct);
    }

    private static async Task<int> StreamCandidatesAsync(ScanHarness h)
    {
        await using var db = await h.ContextAsync();
        return await StreamDetailsCandidates.Query(db).CountAsync(Ct);
    }

    private static StreamDetailsRecovery Recovery(ScanHarness h) =>
        h.Host.Services.GetServices<IModuleJobRecovery>().OfType<StreamDetailsRecovery>().Single();

    private static async Task<Job> RunRecoveryAndWaitAsync(ScanHarness h)
    {
        await Recovery(h).RecoverAsync(h.Host.Services.GetRequiredService<IJobScheduler>(), Ct);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            await using var db = await h.ContextAsync();
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.StreamDetails, Ct);
            if (job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                return job;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"stream-details stayed {job.State}");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>Answers by path and call number; records every probed path in call order.</summary>
    private sealed class ScriptedProbe(Func<string, int, ProbeAttempt> answer) : IMediaProbe
    {
        private readonly ConcurrentQueue<string> _calls = new();

        public IReadOnlyList<string> Calls => [.. _calls];

        public async Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken) =>
            (await TryProbeAsync(path, cancellationToken)).Result;

        public Task<ProbeAttempt> TryProbeAsync(string path, CancellationToken cancellationToken)
        {
            var call = _calls.Count;
            _calls.Enqueue(path);
            return Task.FromResult(answer(path, call));
        }
    }
}
