using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>
/// <c>housekeeping</c>-Schritt <c>subtitle-cache</c> (Review M-6): löscht WebVTT- und ASS-Dateien unter
/// <c>{Paths:Cache}/subtitles</c> ohne Zugriff seit <see cref="MaxAge"/> (die mtime der Cache-Datei ist der letzte Zugriff,
/// <see cref="SubtitleCache"/> frischt sie auf) und liegen gebliebene temporäre Dateien nach einem Tag. Font cache (D134):
/// indexes older than <see cref="MaxAge"/> first, then a blob only when no remaining index refers to it and its mtime is
/// still older than <see cref="MaxAge"/> right before the deletion (a new index refreshes the blob first), temporary
/// folders after a day. Nur Dateisystem, keine Zeile der DB.
/// </summary>
public sealed class SubtitleCacheStep(ISubtitleCache cache, IFontAttachments fonts) : IHousekeepingStep
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private static readonly TimeSpan TempAge = TimeSpan.FromDays(1);

    public string Name => "subtitle-cache";

    public int Order => 85;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var now = context.Now.UtcDateTime;
        var deleted = 0;
        var root = new DirectoryInfo(cache.Root);
        if (root.Exists)
        {
            foreach (var file in root.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var limit = file.Name.Contains(".tmp", StringComparison.Ordinal) ? TempAge : MaxAge;
                if (now - file.LastWriteTimeUtc > limit && TryDelete(file))
                    deleted++;
            }
        }
        deleted += CleanFonts(now, cancellationToken);
        return Task.FromResult(new HousekeepingStepResult(deleted));
    }

    private int CleanFonts(DateTime now, CancellationToken cancellationToken)
    {
        var deleted = 0;
        var indexes = new DirectoryInfo(Path.Combine(fonts.Root, FontAttachments.IndexFolder));
        if (indexes.Exists)
        {
            foreach (var index in indexes.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var limit = index.Name.EndsWith(".tmp", StringComparison.Ordinal) ? TempAge : MaxAge;
                if (now - index.LastWriteTimeUtc > limit && TryDelete(index))
                    deleted++;
            }
        }

        var blobs = new DirectoryInfo(Path.Combine(fonts.Root, FontAttachments.BlobsFolder));
        if (blobs.Exists)
        {
            var referenced = fonts.ReferencedBlobs();
            foreach (var blob in blobs.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (referenced.Contains(blob.Name))
                    continue;
                blob.Refresh();
                if (blob.Exists && now - blob.LastWriteTimeUtc > MaxAge && TryDelete(blob))
                    deleted++;
            }
        }

        var temp = new DirectoryInfo(Path.Combine(fonts.Root, FontAttachments.TempFolder));
        if (temp.Exists)
        {
            foreach (var folder in temp.EnumerateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (now - folder.LastWriteTimeUtc > TempAge && TryDelete(folder))
                    deleted++;
            }
        }
        return deleted;
    }

    private static bool TryDelete(FileSystemInfo entry)
    {
        try
        {
            if (entry is DirectoryInfo folder)
                folder.Delete(recursive: true);
            else
                entry.Delete();
            return true;
        }
        catch (IOException)
        {
            // Gerade in Benutzung oder schon weg: nächster Lauf.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // Ebenso.
            return false;
        }
    }
}
