using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Scanning.Chapters;

namespace Snugshelf.Scanning.Probing;

/// <summary>
/// Kandidaten für <c>stream-details</c> (M3 Nachzug): Videospuren im Container ohne <c>Profile</c>, <c>Level</c> und
/// <c>BitDepth</c> (Bestand vor <c>AddStreamVideoDetails</c>) in einer vorhandenen Datei. Einmal geprüft, aber ohne Werte
/// (ffprobe kennt sie für den Codec nicht), steht <c>Level = 0</c>: Das gilt in <c>VideoSupport</c> als unbekannt und
/// fällt aus den Kandidaten. Dazu Videospuren mehrteiliger Versionen ohne <c>Width</c> (D88 Nachzug, Bestand vor
/// <c>AddStreamDimensions</c>): Nur dort vergleicht <c>MediaParts</c> die Auflösung, alle übrigen Dateien bekommen sie
/// erst beim nächsten Scan einer geänderten Datei. Ohne Wert steht <c>Width = 0</c>. Ebenso Audiospuren mehrteiliger
/// Versionen ohne <c>SampleRate</c> (D88 Nachzug 2, Bestand vor <c>AddStreamSampleRate</c>), ohne Wert <c>SampleRate = 0</c>.
/// Und Videospuren ohne <c>FrameRate</c> in Dateien mit externer MicroDVD-Spur (D89, Bestand vor <c>AddStreamFrameRate</c>,
/// nur dort braucht die Umwandlung die Bildrate), ohne Wert <c>FrameRate = 0</c>.
/// </summary>
public static class StreamDetailsCandidates
{
    /// <summary>Level für „geprüft, ohne Werte“.</summary>
    public const int ProbedWithoutValues = 0;

    public static IQueryable<MediaStream> Query(SnugshelfDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        var files = db.MediaFiles.Where(f => f.MissingSince == null && f.LibraryFolderId != null);
        var multiPart = db.MediaFiles.Where(f => db.MediaFiles.Count(o => o.MediaVersionId == f.MediaVersionId) > 1);
        var microDvd = db.MediaStreams.Where(m => m.ExternalPath != null && m.Codec == SubtitleCodecs.MicroDvd);
        return db.MediaStreams.Where(s => s.ExternalPath == null
            && ((s.Type == MediaStreamType.Video
                    && ((s.Profile == null && s.Level == null && s.BitDepth == null) || (s.Width == null && multiPart.Any(f => f.Id == s.MediaFileId))
                        || (s.FrameRate == null && microDvd.Any(m => m.MediaFileId == s.MediaFileId))))
                || (s.Type == MediaStreamType.Audio && s.SampleRate == null && multiPart.Any(f => f.Id == s.MediaFileId)))
            && files.Any(f => f.Id == s.MediaFileId));
    }
}

/// <summary>
/// Job <c>stream-details</c> (M3 Nachzug, Backfill von Review 2026-11-23 B-4): analysiert die Dateien der Kandidaten
/// erneut und trägt nur <c>Profile</c>, <c>Level</c>, <c>BitDepth</c> und (bei Teilen, D88) <c>Width</c>/<c>Height</c> der
/// Videospur, <c>FrameRate</c> (D89) bzw. <c>SampleRate</c> der Audiospur mit demselben Index nach. ffprobe
/// läuft außerhalb jeder Transaktion (SQLite beginnt mit <c>BEGIN IMMEDIATE</c>, die Schreibsperre hielte sonst so lange
/// wie die Analyse, vgl. B1-d), geschrieben wird je Datei per <c>ExecuteUpdate</c> mit der Bedingung „noch leer“. Kein
/// Lock: Ein Scan ersetzt die Spuren nur bei geänderter Datei, das Update trifft dann keine Zeile mehr. Eine Datei, deren
/// Größe oder mtime nicht mehr zur DB passt, bleibt für den nächsten Scan liegen.
/// </summary>
/// <remarks>
/// Two phases (M6 <c>m6-chapters</c>): phase 1 fills the stream details above without a lock, phase 2
/// (<see cref="ChapterBackfillJob"/>) stores the chapters of files without <c>ChaptersProbedAt</c> under <c>scan:{libraryId}</c>,
/// because the scan replaces a changed file's chapter rows between load and save and an insert in between would fail its batch.
/// Two <c>stream-details</c> jobs may run at once (admin start); the conditional writes of both phases prevent duplicate rows.
/// </remarks>
public sealed partial class StreamDetailsJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IMediaProbe probe,
    ChapterBackfillJob chapters,
    ILogger<StreamDetailsJobHandler> logger) : IJobHandler
{
    /// <summary>Dateien je Abfrage der Kandidaten.</summary>
    public const int BatchSize = 50;

    public string Kind => JobKinds.StreamDetails;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        // Nur geänderte Dateien bleiben Kandidaten, alle anderen fallen mit dem Update heraus (auch mit Level = 0).
        var skipped = new HashSet<Guid>();
        long updated = 0, unchanged = 0, stale = 0, done = 0;
        int total;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            total = await StreamDetailsCandidates.Query(db).Select(s => s.MediaFileId).Distinct().CountAsync(cancellationToken).ConfigureAwait(false);
        total += await chapters.CountAsync(cancellationToken).ConfigureAwait(false);
        var chapterResult = new ChapterBackfillResult(0, 0, 0, 0, 0, 0, 0, 0, 0);

        while (true)
        {
            List<Candidate> batch;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                var fileIds = await StreamDetailsCandidates.Query(db).Select(s => s.MediaFileId).Where(id => !skipped.Contains(id))
                    .Distinct().OrderBy(id => id).Take(BatchSize).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (fileIds.Count == 0)
                    break;
                batch = await db.MediaFiles.AsNoTracking().Where(f => fileIds.Contains(f.Id))
                    .Select(f => new Candidate(f.Id, f.Path, f.Size, f.MTime,
                        StreamDetailsCandidates.Query(db).Where(s => s.MediaFileId == f.Id).Select(s => new CandidateStream(s.Id, s.Index, s.Type)).ToList()))
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var file in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                done++;
                if (!ProbedFile.Unchanged(file.Path, file.Size, file.MTime))
                {
                    skipped.Add(file.Id);
                    stale++;
                    continue;
                }
                var result = await probe.ProbeAsync(file.Path, cancellationToken).ConfigureAwait(false);
                await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                foreach (var stream in file.Streams)
                {
                    if (stream.Type == MediaStreamType.Audio)
                    {
                        var rate = result?.Streams.FirstOrDefault(p => p.Index == stream.Index && p.Type == MediaStreamType.Audio)?.SampleRate;
                        var rated = await db.MediaStreams.Where(s => s.Id == stream.Id && s.SampleRate == null)
                            .ExecuteUpdateAsync(u => u.SetProperty(s => s.SampleRate, rate ?? StreamDetailsCandidates.ProbedWithoutValues), cancellationToken)
                            .ConfigureAwait(false);
                        if (rated > 0 && rate is not null)
                            updated++;
                        else if (rated > 0)
                            unchanged++;
                        continue;
                    }
                    var probed = result?.Streams.FirstOrDefault(p => p.Index == stream.Index && p.Type == MediaStreamType.Video);
                    var profile = probed?.Profile;
                    var bitDepth = probed?.BitDepth;
                    var level = probed?.Level ?? (profile is null && bitDepth is null ? StreamDetailsCandidates.ProbedWithoutValues : null);
                    var width = probed?.Width ?? StreamDetailsCandidates.ProbedWithoutValues;
                    var height = probed?.Height;
                    var sized = await db.MediaStreams.Where(s => s.Id == stream.Id && s.Width == null)
                        .ExecuteUpdateAsync(u => u.SetProperty(s => s.Width, width).SetProperty(s => s.Height, height), cancellationToken)
                        .ConfigureAwait(false);
                    var frameRate = probed?.FrameRate ?? StreamDetailsCandidates.ProbedWithoutValues;
                    sized += await db.MediaStreams.Where(s => s.Id == stream.Id && s.FrameRate == null)
                        .ExecuteUpdateAsync(u => u.SetProperty(s => s.FrameRate, frameRate), cancellationToken)
                        .ConfigureAwait(false);
                    var rows = await db.MediaStreams
                        .Where(s => s.Id == stream.Id && s.Profile == null && s.Level == null && s.BitDepth == null)
                        .ExecuteUpdateAsync(u => u.SetProperty(s => s.Profile, profile).SetProperty(s => s.Level, level).SetProperty(s => s.BitDepth, bitDepth),
                            cancellationToken).ConfigureAwait(false);
                    if (rows == 0)
                    {
                        if (sized > 0)
                            updated++;
                        continue;
                    }
                    if (profile is null && bitDepth is null && probed?.Level is null)
                        unchanged++;
                    else
                        updated++;
                }
            }
            context.SetResult(Counters(updated, unchanged, stale, chapterResult));
            if (total > 0)
                context.ReportProgress(Math.Min(1, done / (double)total));
        }
        LogFinished(logger, updated, unchanged, stale);

        var streamDone = done;
        var firstChapterFile = true;
        chapterResult = await chapters.RunAsync(result =>
        {
            chapterResult = result;
            if (firstChapterFile)
            {
                firstChapterFile = false;
                context.SetResult(Counters(updated, unchanged, stale, result));
            }
            if (total > 0)
                context.ReportProgress(Math.Min(1, (streamDone + result.Done) / (double)total));
        }, cancellationToken).ConfigureAwait(false);

        context.SetResult(Counters(updated, unchanged, stale, chapterResult));
    }

    private static Dictionary<string, long> Counters(long updated, long unchanged, long stale, ChapterBackfillResult chapters) => new(StringComparer.Ordinal)
    {
        ["streams-updated"] = updated,
        ["streams-without-values"] = unchanged,
        ["files-changed"] = stale,
        ["chapter-files"] = chapters.FilesWithChapters,
        ["chapter-files-without"] = chapters.FilesWithoutChapters,
        ["chapters"] = chapters.Chapters,
        ["chapter-files-changed"] = chapters.FilesChanged,
        ["chapter-probe-failed"] = chapters.ProbeFailed,
        ["chapter-probe-timeout"] = chapters.ProbeTimedOut,
        ["chapter-probe-unavailable"] = chapters.ProbeUnavailable,
        ["chapter-write-failed"] = chapters.WriteFailed,
    };

    private sealed record Candidate(Guid Id, string Path, long Size, DateTimeOffset MTime, List<CandidateStream> Streams);

    private sealed record CandidateStream(Guid Id, int Index, MediaStreamType Type);

    [LoggerMessage(Level = LogLevel.Information, Message = "stream-details finished: {Updated} streams updated, {WithoutValues} without values, {Changed} files changed since the last scan")]
    private static partial void LogFinished(ILogger logger, long updated, long withoutValues, long changed);
}

/// <summary>Size and mtime check shared by both phases of <c>stream-details</c>.</summary>
internal static class ProbedFile
{
    /// <summary>Datei vorhanden und mit Größe und mtime wie in der DB (sonst analysiert sie der nächste Scan).</summary>
    public static bool Unchanged(string path, long size, DateTimeOffset mtime)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length == size
                && SnugshelfDbContext.TruncateToMicroseconds(new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)) == mtime;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Startschritt 15 (vor dem Einlesen der <c>Queued</c>-Jobs): stellt <c>stream-details</c> ein, solange es Kandidaten gibt
/// und kein aktiver Auftrag dieser Art besteht. So läuft der Backfill nach dem Update einmal durch und setzt nach einem
/// Abbruch beim nächsten Start fort.
/// </summary>
public sealed class StreamDetailsRecovery(IDbContextFactory<SnugshelfDbContext> contexts) : IModuleJobRecovery
{
    public async Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var active = await db.Jobs.AnyAsync(j => j.Kind == JobKinds.StreamDetails
                && (j.State == JobState.Queued || j.State == JobState.Running), cancellationToken).ConfigureAwait(false);
            if (active || !(await StreamDetailsCandidates.Query(db).AnyAsync(cancellationToken).ConfigureAwait(false)
                    || await ChapterCandidates.Query(db).AnyAsync(cancellationToken).ConfigureAwait(false)))
                return;
        }
        await scheduler.EnqueueAsync(new JobRequest(JobKinds.StreamDetails), cancellationToken).ConfigureAwait(false);
    }
}
