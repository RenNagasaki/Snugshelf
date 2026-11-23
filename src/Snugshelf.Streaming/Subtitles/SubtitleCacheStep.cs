using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>
/// <c>housekeeping</c>-Schritt <c>subtitle-cache</c> (Review M-6): löscht WebVTT-Dateien unter
/// <c>{Paths:Cache}/subtitles</c> ohne Zugriff seit <see cref="MaxAge"/> (die mtime der Cache-Datei ist der letzte Zugriff,
/// <see cref="SubtitleCache"/> frischt sie auf) und liegen gebliebene temporäre Dateien nach einem Tag. Nur Dateisystem,
/// keine Zeile der DB.
/// </summary>
public sealed class SubtitleCacheStep(ISubtitleCache cache) : IHousekeepingStep
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private static readonly TimeSpan TempAge = TimeSpan.FromDays(1);

    public string Name => "subtitle-cache";

    public int Order => 85;

    public Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var root = new DirectoryInfo(cache.Root);
        if (!root.Exists)
            return Task.FromResult(new HousekeepingStepResult(0));
        var now = context.Now.UtcDateTime;
        var deleted = 0;
        foreach (var file in root.EnumerateFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var limit = file.Name.EndsWith(".tmp", StringComparison.Ordinal) ? TempAge : MaxAge;
            if (now - file.LastWriteTimeUtc <= limit)
                continue;
            try
            {
                file.Delete();
                deleted++;
            }
            catch (IOException)
            {
                // Gerade in Benutzung oder schon weg: nächster Lauf.
            }
            catch (UnauthorizedAccessException)
            {
                // Ebenso.
            }
        }
        return Task.FromResult(new HousekeepingStepResult(deleted));
    }
}
