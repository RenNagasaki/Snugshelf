using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.Scanning.Chapters;

/// <summary>Counters of one chapter phase; <see cref="Done"/> counts the files handled, including those skipped in bulk.</summary>
public sealed record ChapterBackfillResult(
    long FilesWithChapters,
    long FilesWithoutChapters,
    long Chapters,
    long FilesChanged,
    long ProbeFailed,
    long ProbeTimedOut,
    long ProbeUnavailable,
    long WriteFailed,
    long Done);

/// <summary>
/// Phase 2 of <c>stream-details</c> (M6 <c>m6-chapters</c>): probes every <see cref="ChapterCandidates"/> file once and
/// stores its chapters with <c>ChaptersProbedAt</c>. ffprobe runs outside lock and transaction; the write runs under
/// <c>scan:{libraryId}</c> and only while the file still matches the size and mtime read before the probe. A timed-out
/// file stays a candidate, three timeouts in a row skip the rest of its library for this run, a missing ffprobe ends the phase.
/// </summary>
public sealed partial class ChapterBackfillJob(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IMediaProbe probe,
    IJobLock locks,
    TimeProvider time,
    ILogger<ChapterBackfillJob> logger)
{
    public const int BatchSize = 50;

    private const int TimeoutsBeforeLibrarySkip = 3;

    private IDbContextFactory<SnugshelfDbContext> Contexts => contexts;

    private IMediaProbe Probe => probe;

    private IJobLock Locks => locks;

    private TimeProvider Time => time;

    private ILogger Logger => logger;

    public async Task<int> CountAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await ChapterCandidates.Query(db).CountAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ChapterBackfillResult> RunAsync(Action<ChapterBackfillResult> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var run = new Run(this, progress);
        return await run.ExecuteAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class Run(ChapterBackfillJob job, Action<ChapterBackfillResult> progress)
    {
        private readonly HashSet<Guid> _skipped = [];
        private readonly HashSet<Guid> _skippedLibraries = [];
        private readonly Dictionary<Guid, int> _timeoutsInARow = [];
        private long _withChapters, _withoutChapters, _chapters, _changed, _failed, _timedOut, _unavailable, _writeFailed, _done;

        private ChapterBackfillResult Result =>
            new(_withChapters, _withoutChapters, _chapters, _changed, _failed, _timedOut, _unavailable, _writeFailed, _done);

        public async Task<ChapterBackfillResult> ExecuteAsync(CancellationToken cancellationToken)
        {
            LogStarting(job.Logger, await job.CountAsync(cancellationToken).ConfigureAwait(false));
            try
            {
                while (await NextBatchAsync(cancellationToken).ConfigureAwait(false) is { Count: > 0 } batch)
                {
                    foreach (var file in batch)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (_skippedLibraries.Contains(file.LibraryId))
                            continue;
                        if (!await HandleAsync(file, cancellationToken).ConfigureAwait(false))
                            return Result;
                        progress(Result);
                    }
                }
                return Result;
            }
            finally
            {
                var result = Result;
                LogFinished(job.Logger, result.FilesWithChapters, result.FilesWithoutChapters, result.Chapters, result.FilesChanged,
                    result.ProbeFailed, result.ProbeTimedOut, result.ProbeUnavailable, result.WriteFailed);
            }
        }

        /// <returns><c>false</c> when the phase ends (ffprobe unavailable).</returns>
        private async Task<bool> HandleAsync(Candidate file, CancellationToken cancellationToken)
        {
            if (!ProbedFile.Unchanged(file.Path, file.Size, file.MTime))
            {
                _skipped.Add(file.Id);
                _changed++;
                _done++;
                return true;
            }

            var attempt = await job.Probe.TryProbeAsync(file.Path, cancellationToken).ConfigureAwait(false);
            switch (attempt.Status)
            {
                case ProbeStatus.TimedOut:
                    _skipped.Add(file.Id);
                    _timedOut++;
                    _done++;
                    var inARow = _timeoutsInARow[file.LibraryId] = _timeoutsInARow.GetValueOrDefault(file.LibraryId) + 1;
                    if (inARow >= TimeoutsBeforeLibrarySkip)
                    {
                        var rest = await RemainingAsync(file.LibraryId, cancellationToken).ConfigureAwait(false);
                        _skippedLibraries.Add(file.LibraryId);
                        _timedOut += rest;
                        _done += rest;
                        LogLibrarySkipped(job.Logger, file.LibraryId, rest);
                    }
                    return true;
                case ProbeStatus.Unavailable:
                    var remaining = await RemainingAsync(null, cancellationToken).ConfigureAwait(false);
                    _unavailable += remaining;
                    _done += remaining;
                    progress(Result);
                    LogUnavailable(job.Logger, remaining);
                    return false;
            }

            _timeoutsInARow[file.LibraryId] = 0;
            var chapters = ChapterRows.For(file.Id, attempt.Result?.Chapters);
            try
            {
                if (await WriteAsync(file, chapters, cancellationToken).ConfigureAwait(false))
                {
                    if (attempt.Status != ProbeStatus.Ok)
                        _failed++;
                    else if (chapters.Count > 0)
                        _withChapters++;
                    else
                        _withoutChapters++;
                    _chapters += chapters.Count;
                }
            }
            catch (Exception e) when (e is DbUpdateException or DbException)
            {
                LogWriteFailed(job.Logger, file.Path, e.Message);
                _skipped.Add(file.Id);
                _writeFailed++;
            }
            _done++;
            return true;
        }

        private async Task<bool> WriteAsync(Candidate file, IReadOnlyList<MediaChapter> chapters, CancellationToken cancellationToken)
        {
            // The scan replaces a changed file's rows between load and save; an insert
            // in between would fail its whole batch on the unique index.
            await using var held = await job.Locks.AcquireAllAsync([JobLockKeys.Scan(file.LibraryId)], cancellationToken).ConfigureAwait(false);
            await using var db = await job.Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var now = job.Time.GetUtcNow();
            var marked = await db.MediaFiles
                .Where(f => f.Id == file.Id && f.ChaptersProbedAt == null && f.Size == file.Size && f.MTime == file.MTime)
                .ExecuteUpdateAsync(u => u.SetProperty(f => f.ChaptersProbedAt, now), cancellationToken).ConfigureAwait(false);
            if (marked != 1)
                return false;
            db.MediaChapters.AddRange(chapters);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        private async Task<List<Candidate>> NextBatchAsync(CancellationToken cancellationToken)
        {
            await using var db = await job.Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            return await Open(db)
                .OrderBy(c => c.File.Id).Take(BatchSize)
                .Select(c => new Candidate(c.File.Id, c.File.Path, c.File.Size, c.File.MTime, c.LibraryId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<long> RemainingAsync(Guid? libraryId, CancellationToken cancellationToken)
        {
            await using var db = await job.Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var open = Open(db);
            if (libraryId is { } id)
                open = open.Where(c => c.LibraryId == id);
            return await open.LongCountAsync(cancellationToken).ConfigureAwait(false);
        }

        private IQueryable<OpenFile> Open(SnugshelfDbContext db) =>
            ChapterCandidates.Query(db).Where(f => !_skipped.Contains(f.Id))
                .Join(db.LibraryFolders, f => f.LibraryFolderId, lf => (Guid?)lf.Id, (f, lf) => new OpenFile { File = f, LibraryId = lf.LibraryId })
                .Where(c => !_skippedLibraries.Contains(c.LibraryId));
    }

    private sealed class OpenFile
    {
        public required MediaFile File { get; init; }

        public Guid LibraryId { get; init; }
    }

    private sealed record Candidate(Guid Id, string Path, long Size, DateTimeOffset MTime, Guid LibraryId);

    [LoggerMessage(Level = LogLevel.Information, Message = "stream-details chapter phase: {Candidates} files without a chapter probe")]
    private static partial void LogStarting(ILogger logger, int candidates);

    [LoggerMessage(Level = LogLevel.Information, Message = "stream-details chapter phase finished: {WithChapters} files with chapters, {WithoutChapters} without, {Chapters} chapters, {Changed} files changed since the last scan, {Failed} unreadable, {TimedOut} timed out, {Unavailable} not probed (ffprobe unavailable), {WriteFailed} write failures")]
    private static partial void LogFinished(ILogger logger, long withChapters, long withoutChapters, long chapters, long changed, long failed,
        long timedOut, long unavailable, long writeFailed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "stream-details chapter phase: three ffprobe timeouts in a row in library {LibraryId}, skipping its {Remaining} remaining files in this run")]
    private static partial void LogLibrarySkipped(ILogger logger, Guid libraryId, long remaining);

    [LoggerMessage(Level = LogLevel.Warning, Message = "stream-details chapter phase ended: ffprobe is unavailable, {Remaining} files left unprobed")]
    private static partial void LogUnavailable(ILogger logger, long remaining);

    [LoggerMessage(Level = LogLevel.Warning, Message = "stream-details chapter phase: storing the chapters of {Path} failed: {Message}")]
    private static partial void LogWriteFailed(ILogger logger, string path, string message);
}
