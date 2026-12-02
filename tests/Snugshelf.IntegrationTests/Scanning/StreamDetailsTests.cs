using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Scanning;

/// <summary>Job <c>stream-details</c> (M3 Nachzug): Backfill von Profile/Level/BitDepth (und Auflösung bzw. Abtastrate bei Teilen, D88) für den Bestand, beide Provider.</summary>
public sealed class StreamDetailsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backfill_fills_video_details_marks_probed_without_values_and_leaves_changed_files(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("films");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var b = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        var c = ScanHarness.Write(root, "C (2003)/C (2003).mkv");
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        Assert.Equal(3, await CandidatesAsync(h));

        // Nach dem Scan geändert: bleibt für den nächsten Scan liegen, wird nicht analysiert.
        File.WriteAllText(c, "changed video");
        h.Probe.Override = path => new ProbeResult("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
        [
            path == a || path == c
                ? new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, "High 10", 41, 10)
                : new ProbedStream(0, MediaStreamType.Video, "mpeg2video", null, null, null, true, false),
            new ProbedStream(1, MediaStreamType.Audio, "aac", "ger", "Deutsch", 2, true, false),
        ]);
        h.Probe.Probed.Clear();

        var job = await RunRecoveryAndWaitAsync(h);

        Assert.Equal(JobState.Succeeded, job.State);
        var result = JobResults.Read(job.Result)!;
        Assert.Equal(1, result["streams-updated"]);
        Assert.Equal(1, result["streams-without-values"]);
        Assert.Equal(1, result["files-changed"]);
        Assert.Equal(0, result["chapters"]);
        Assert.Equal([a, b], h.Probe.Probed.Order(StringComparer.Ordinal));

        await using var db = await h.ContextAsync();
        var streams = await db.MediaStreams.AsNoTracking().Join(db.MediaFiles, s => s.MediaFileId, f => f.Id, (s, f) => new { f.Path, Stream = s })
            .ToListAsync(Ct);
        var videoA = streams.Single(x => x.Path == a && x.Stream.Type == MediaStreamType.Video).Stream;
        Assert.Equal(("High 10", 41, 10), (videoA.Profile, videoA.Level, videoA.BitDepth));
        var videoB = streams.Single(x => x.Path == b && x.Stream.Type == MediaStreamType.Video).Stream;
        Assert.Equal((null, StreamDetailsCandidates.ProbedWithoutValues, null), (videoB.Profile, videoB.Level, videoB.BitDepth));
        var videoC = streams.Single(x => x.Path == c && x.Stream.Type == MediaStreamType.Video).Stream;
        Assert.Equal((null, null, null), (videoC.Profile, videoC.Level, videoC.BitDepth));
        Assert.All(streams.Where(x => x.Stream.Type == MediaStreamType.Audio), x => Assert.Null(x.Stream.Level));

        // Nach dem nächsten Scan (neue Analyse von C mit Werten) gibt es keine Kandidaten mehr, der Start stellt nichts ein.
        await h.ScanAsync(library.Id);
        Assert.Equal(0, await CandidatesAsync(h));
        await Recovery(h).RecoverAsync(h.Host.Services.GetRequiredService<IJobScheduler>(), Ct);
        await using var check = await h.ContextAsync();
        Assert.Equal(1, await check.Jobs.CountAsync(j => j.Kind == JobKinds.StreamDetails, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backfill_fills_dimensions_only_for_parts(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("films");
        var cd1 = ScanHarness.Write(root, "A (2001)/A (2001) cd1.mkv");
        var cd2 = ScanHarness.Write(root, "A (2001)/A (2001) cd2.mkv");
        var single = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        h.Probe.Override = path => new ProbeResult("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
            [new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, "High", 41, 8, 1920, 1080)]);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        Assert.Equal(0, await CandidatesAsync(h));

        // Bestand vor AddStreamDimensions: Profil bekannt, Auflösung leer.
        await using (var db = await h.ContextAsync())
            await db.MediaStreams.ExecuteUpdateAsync(u => u.SetProperty(s => s.Width, (int?)null).SetProperty(s => s.Height, (int?)null), Ct);
        Assert.Equal(2, await CandidatesAsync(h));
        h.Probe.Override = path => new ProbeResult("mkv", 8_000_000, 1920, 1080, "SDR", TimeSpan.FromMinutes(42),
            [new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, "High", 41, 8, path == cd2 ? 1280 : 1920, path == cd2 ? 720 : 1080)]);
        h.Probe.Probed.Clear();

        var job = await RunRecoveryAndWaitAsync(h);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(2, JobResults.Read(job.Result)!["streams-updated"]);
        Assert.Equal([cd1, cd2], h.Probe.Probed.Order(StringComparer.Ordinal));
        await using var check = await h.ContextAsync();
        var sizes = await check.MediaStreams.AsNoTracking().Join(check.MediaFiles, s => s.MediaFileId, f => f.Id, (s, f) => new { f.Path, s.Width, s.Height })
            .ToListAsync(Ct);
        Assert.Equal(((int?)1920, (int?)1080), sizes.Where(x => x.Path == cd1).Select(x => (x.Width, x.Height)).Single());
        Assert.Equal(((int?)1280, (int?)720), sizes.Where(x => x.Path == cd2).Select(x => (x.Width, x.Height)).Single());
        Assert.Equal(((int?)null, (int?)null), sizes.Where(x => x.Path == single).Select(x => (x.Width, x.Height)).Single());
        Assert.Equal(0, await CandidatesAsync(h));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Backfill_fills_sample_rate_only_for_parts(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("films");
        var cd1 = ScanHarness.Write(root, "A (2001)/A (2001) cd1.mkv");
        var cd2 = ScanHarness.Write(root, "A (2001)/A (2001) cd2.mkv");
        var single = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        ProbeResult Probe(string path, int? rate) => new("avi", 1_500_000, 640, 352, "SDR", TimeSpan.FromMinutes(50),
        [
            new ProbedStream(0, MediaStreamType.Video, "mpeg4", null, null, null, true, false, "Advanced Simple Profile", 5, 8, 640, 352),
            new ProbedStream(1, MediaStreamType.Audio, "mp3", null, null, 2, true, false, SampleRate: rate),
        ]);
        h.Probe.Override = path => Probe(path, 48_000);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);
        Assert.Equal(0, await CandidatesAsync(h));

        // Bestand vor AddStreamSampleRate: Abtastrate leer. cd2 mit 44,1 kHz, ohne Wert bei der Einzeldatei bliebe sie Kandidat.
        await using (var db = await h.ContextAsync())
            await db.MediaStreams.ExecuteUpdateAsync(u => u.SetProperty(s => s.SampleRate, (int?)null), Ct);
        Assert.Equal(2, await CandidatesAsync(h));
        h.Probe.Override = path => Probe(path, path == cd2 ? 44_100 : path == cd1 ? 48_000 : null);
        h.Probe.Probed.Clear();

        var job = await RunRecoveryAndWaitAsync(h);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(2, JobResults.Read(job.Result)!["streams-updated"]);
        Assert.Equal([cd1, cd2], h.Probe.Probed.Order(StringComparer.Ordinal));
        await using var check = await h.ContextAsync();
        var rates = await check.MediaStreams.AsNoTracking().Where(s => s.Type == MediaStreamType.Audio)
            .Join(check.MediaFiles, s => s.MediaFileId, f => f.Id, (s, f) => new { f.Path, s.SampleRate }).ToListAsync(Ct);
        Assert.Equal(48_000, rates.Single(x => x.Path == cd1).SampleRate);
        Assert.Equal(44_100, rates.Single(x => x.Path == cd2).SampleRate);
        Assert.Null(rates.Single(x => x.Path == single).SampleRate);
        Assert.Equal(0, await CandidatesAsync(h));
    }

    /// <summary>
    /// D89: Eine <c>.sub</c> mit MicroDVD-Text ist ein Text-Untertitel. Bestand mit <c>dvd_subtitle</c> ersetzt der nächste Scan
    /// bei gleichem Pfad (neue Stream-ID), die Bildrate der Videospur trägt <c>stream-details</c> nur bei solchen Dateien nach.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Microdvd_sub_is_text_replaces_old_rows_and_backfills_frame_rate(DatabaseKind kind)
    {
        await using var h = await ScanHarness.StartAsync(kind, postgres);
        var root = h.Folder("films");
        var a = ScanHarness.Write(root, "A (2001)/A (2001).mkv");
        var sub = ScanHarness.Write(root, "A (2001)/A (2001).de.sub", "{250}{300}Hallo\n");
        var b = ScanHarness.Write(root, "B (2002)/B (2002).mkv");
        ProbeResult Probe(string path, double? fps) => new("mkv", 1_500_000, 720, 576, "SDR", TimeSpan.FromMinutes(90),
            [new ProbedStream(0, MediaStreamType.Video, "h264", null, null, null, true, false, "High", 30, 8, 720, 576, FrameRate: fps)]);
        h.Probe.Override = path => Probe(path, null);
        var library = await h.CreateLibraryAsync(LibraryTypeNames.Movies, root);
        await h.ScanAsync(library.Id);

        Guid oldId;
        await using (var db = await h.ContextAsync())
        {
            var external = await db.MediaStreams.SingleAsync(s => s.ExternalPath == sub, Ct);
            Assert.Equal(("microdvd", "de"), (external.Codec, external.Language));
            // Bestand vor D89: dieselbe Datei als VobSub.
            await db.MediaStreams.Where(s => s.Id == external.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.Codec, "dvd_subtitle"), Ct);
            oldId = external.Id;
        }
        // Als VobSub braucht die Datei keine Bildrate.
        Assert.Equal(0, await CandidatesAsync(h));

        await h.ScanAsync(library.Id);
        await using (var db = await h.ContextAsync())
        {
            var replaced = await db.MediaStreams.SingleAsync(s => s.ExternalPath == sub, Ct);
            Assert.Equal("microdvd", replaced.Codec);
            Assert.NotEqual(oldId, replaced.Id);
        }
        Assert.Equal(1, await CandidatesAsync(h));

        h.Probe.Override = path => Probe(path, 25);
        h.Probe.Probed.Clear();
        var job = await RunRecoveryAndWaitAsync(h);

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal([a], h.Probe.Probed);
        await using var check = await h.ContextAsync();
        var rates = await check.MediaStreams.AsNoTracking().Where(s => s.Type == MediaStreamType.Video)
            .Join(check.MediaFiles, s => s.MediaFileId, f => f.Id, (s, f) => new { f.Path, s.FrameRate }).ToListAsync(Ct);
        Assert.Equal(25, rates.Single(x => x.Path == a).FrameRate);
        Assert.Null(rates.Single(x => x.Path == b).FrameRate);
        Assert.Equal(0, await CandidatesAsync(h));
    }

    private static StreamDetailsRecovery Recovery(ScanHarness h) =>
        h.Host.Services.GetServices<IModuleJobRecovery>().OfType<StreamDetailsRecovery>().Single();

    private static async Task<int> CandidatesAsync(ScanHarness h)
    {
        await using var db = await h.ContextAsync();
        return await StreamDetailsCandidates.Query(db).CountAsync(Ct);
    }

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
}
