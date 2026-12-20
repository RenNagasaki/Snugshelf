using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Trickplay;

/// <summary>
/// Job <c>trickplay</c> (D126): je Film und Episode der Bibliothek (ohne Ziel: aller Bibliotheken) Vorschaubilder der
/// besten Version (<see cref="TrickplayVersions.Best"/>), wenn sie fehlen, die Quelle sich geändert hat
/// (<see cref="MediaVersion.TrickplaySource"/>), der Cache geleert ist oder <see cref="TrickplayJobParameters.Force"/> gilt.
/// Ohne Laufzeit oder gescheitert bleibt <c>TrickplayCount = 0</c> stehen, damit nicht jede Nacht neu versucht wird.
/// FFmpeg läuft außerhalb jeder Transaktion, geschrieben wird je Version per <c>ExecuteUpdate</c>. Kein Lock: je
/// Bibliothek läuft höchstens ein <c>trickplay</c> (<see cref="JobKinds.MergeWhileQueued"/>), ein Scan oder Grabstein
/// während des Laufs lässt höchstens einen verwaisten Ordner zurück, den <c>trickplay-cache</c> räumt.
/// </summary>
public sealed partial class TrickplayJobHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    TrickplayFiles files,
    TrickplayExtractor extractor,
    IItemKinds kinds,
    ILibraryTypeRegistry libraryTypes,
    TimeProvider time,
    ILogger<TrickplayJobHandler> logger) : IJobHandler
{
    public const string FfmpegUnavailableCode = "trickplay.ffmpeg_unavailable";

    private const int Chunk = 200;

    public string Kind => JobKinds.Trickplay;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await TypeUnavailableAsync(context, cancellationToken).ConfigureAwait(false))
        {
            context.SetResult(new Dictionary<string, long>(StringComparer.Ordinal) { [LibraryJobResults.TypeUnavailable] = 1 });
            return;
        }
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            throw new JobFailedException(FfmpegUnavailableCode, "ffmpeg not found.");
        var parameters = context.ReadParameters<TrickplayJobParameters>() ?? new TrickplayJobParameters();
        var itemIds = await ItemIdsAsync(context, parameters, cancellationToken).ConfigureAwait(false);
        long created = 0, failed = 0, skipped = 0;
        var done = 0;
        foreach (var chunk in itemIds.Chunk(Chunk))
        {
            List<MediaVersion> versions;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                versions = await db.MediaVersions.AsNoTracking().Include(v => v.Files)
                    .Where(v => chunk.Contains(v.ItemId) && v.RemovedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var group in versions.GroupBy(v => v.ItemId))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TrickplayVersions.Best(group) is not { } version || TrickplayVersions.SourceOf(version) is not { } file)
                    continue;
                var source = TrickplaySources.Of(file);
                if (!parameters.Force && version.TrickplayCount is { } count && version.TrickplaySource == source
                    && (count == 0 || files.Complete(version.Id, count)))
                    continue;
                int frames;
                if (TrickplayVersions.DurationOf(version, file) is not { } duration)
                {
                    TrickplayFiles.TryDelete(files.DirectoryOf(version.Id));
                    frames = 0;
                    skipped++;
                }
                else
                {
                    frames = await extractor.ExtractAsync(ffmpeg, version.Id, file.Path, duration, cancellationToken).ConfigureAwait(false);
                    if (frames > 0)
                        created++;
                    else
                    {
                        failed++;
                        LogFailed(logger, version.Id);
                    }
                }
                await SaveAsync(version.Id, frames, source, cancellationToken).ConfigureAwait(false);
            }
            done += chunk.Length;
            context.SetResult(Counters(created, failed, skipped));
            context.ReportProgress(Math.Min(1, done / (double)itemIds.Count));
        }
        context.SetResult(Counters(created, failed, skipped));
        LogFinished(logger, created, failed, skipped);
    }

    /// <summary>A library target whose type is not registered at this start (ADDONS.md 9.2) gets no previews until it is back.</summary>
    private async Task<bool> TypeUnavailableAsync(IJobContext context, CancellationToken cancellationToken)
    {
        if (context.TargetType != JobTargetTypes.Library || context.TargetId is not { } libraryId)
            return false;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var type = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId).Select(l => l.Type).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return type is not null && !libraryTypes.IsRegistered(type);
    }

    private async Task<List<Guid>> ItemIdsAsync(IJobContext context, TrickplayJobParameters parameters, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var progress = kinds.WithFlag(ItemKindFlags.Progress);
        var items = db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty)).Where(i => progress.Contains(i.Kind));
        if (context.TargetType == JobTargetTypes.Library && context.TargetId is { } libraryId)
            items = items.Where(i => i.LibraryId == libraryId);
        else
        {
            var libraries = await db.Libraries.AsNoTracking().Select(l => new { l.Id, l.Type }).ToListAsync(cancellationToken).ConfigureAwait(false);
            var unavailable = libraries.Where(l => !libraryTypes.IsRegistered(l.Type)).Select(l => l.Id).ToList();
            if (unavailable.Count > 0)
                items = items.Where(i => !unavailable.Contains(i.LibraryId));
        }
        if (parameters.ItemIds is null)
            return await items.OrderBy(i => i.Id).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<Guid>();
        foreach (var chunk in parameters.ItemIds.Distinct().Chunk(500))
            found.AddRange(await items.Where(i => chunk.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        return found;
    }

    private async Task SaveAsync(Guid versionId, int frames, string source, CancellationToken cancellationToken)
    {
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await db.MediaVersions.Where(v => v.Id == versionId)
            .ExecuteUpdateAsync(u => u.SetProperty(v => v.TrickplayCount, frames).SetProperty(v => v.TrickplayAt, now)
                .SetProperty(v => v.TrickplaySource, source), cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, long> Counters(long created, long failed, long skipped) => new(StringComparer.Ordinal)
    {
        [TrickplayCounters.Created] = created,
        [TrickplayCounters.Failed] = failed,
        [TrickplayCounters.Skipped] = skipped,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Trickplay frames of version {VersionId} could not be extracted, not retried until the file changes")]
    private static partial void LogFailed(ILogger logger, Guid versionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "trickplay finished: {Created} created, {Failed} failed, {Skipped} without duration")]
    private static partial void LogFinished(ILogger logger, long created, long failed, long skipped);
}
