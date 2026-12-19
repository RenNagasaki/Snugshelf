using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Trickplay;

/// <summary>
/// <c>housekeeping</c>-Schritt <c>trickplay-cache</c> (D126): löscht Ordner unter <c>{Paths:Cache}/trickplay</c>, deren
/// <c>MediaVersion</c> fehlt (harte Löschung) oder ein Grabstein ist, und liegen gebliebene temporäre Ordner nach einem Tag.
/// Liest nur <c>MediaVersion</c>, kein Lock: Ein gleichzeitiger <c>trickplay</c> schreibt höchstens einen Ordner, den der
/// nächste Lauf räumt.
/// </summary>
public sealed class TrickplayCacheStep(TrickplayFiles files) : IHousekeepingStep
{
    private static readonly TimeSpan TempAge = TimeSpan.FromDays(1);

    public string Name => "trickplay-cache";

    public int Order => 86;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var root = new DirectoryInfo(files.Root);
        if (!root.Exists)
            return new HousekeepingStepResult(0);
        var deleted = 0;
        var byVersion = new Dictionary<Guid, DirectoryInfo>();
        foreach (var directory in root.EnumerateDirectories())
        {
            if (directory.Name.EndsWith(TrickplayFiles.TempSuffix, StringComparison.Ordinal))
            {
                if (context.Now.UtcDateTime - directory.LastWriteTimeUtc > TempAge && TrickplayFiles.TryDelete(directory.FullName))
                    deleted++;
            }
            else if (Guid.TryParseExact(directory.Name, "D", out var id))
                byVersion[id] = directory;
        }
        foreach (var chunk in byVersion.Keys.Chunk(500))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var active = await db.MediaVersions.AsNoTracking().Where(v => chunk.Contains(v.Id) && v.RemovedAt == null).Select(v => v.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var orphan in chunk.Except(active))
            {
                if (TrickplayFiles.TryDelete(byVersion[orphan].FullName))
                    deleted++;
            }
        }
        return new HousekeepingStepResult(deleted);
    }
}
