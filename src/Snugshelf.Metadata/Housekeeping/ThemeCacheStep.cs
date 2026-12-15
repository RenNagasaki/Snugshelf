using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Metadata.Themes;

namespace Snugshelf.Metadata.Housekeeping;

/// <summary>
/// <c>housekeeping</c>-Schritt <c>theme-cache</c> (D125 offen, mit D126 nachgezogen, D162): löscht heruntergeladene
/// Titelmusik unter <c>{Paths:Cache}/themes</c>, auf die keine <see cref="ItemTheme"/>-Zeile irgendeiner Quelle und Sprache
/// mit <see cref="ThemeState.Downloaded"/> zeigt (auch Zeilen entfernter Items zählen, damit eine zurückkehrende Bibliothek
/// ihre Dateien behält), und temporäre Dateien nach einem Tag. Hält
/// <c>scan:{lib}</c> aller Bibliotheken wie <see cref="OrphanMetadataStep"/>: Ein Refresh setzt die Referenz auf eine
/// schon vorhandene Datei unter diesem Lock, ohne ihn könnte der Schritt sie zwischen Lesen und Commit löschen.
/// </summary>
public sealed class ThemeCacheStep(ThemeFiles themes, IJobLock locks, HousekeepingOptions options) : IHousekeepingStep
{
    private static readonly TimeSpan TempAge = TimeSpan.FromDays(1);

    public string Name => "theme-cache";

    public int Order => 87;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var root = new DirectoryInfo(themes.Root);
        if (!root.Exists)
            return new HousekeepingStepResult(0);
        await using var held = await HousekeepingLocks.AcquireAllScansAsync(db, locks, options.LockWait, cancellationToken).ConfigureAwait(false);
        var referenced = (await db.ItemThemes.AsNoTracking().Where(t => t.State == ThemeState.Downloaded)
            .Select(t => t.Path).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        var deleted = 0;
        foreach (var file in root.EnumerateFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temporary = file.Name.EndsWith(".tmp", StringComparison.Ordinal);
            if (temporary ? context.Now.UtcDateTime - file.LastWriteTimeUtc <= TempAge : referenced.Contains(file.Name))
                continue;
            try
            {
                file.Delete();
                deleted++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Gerade in Benutzung oder schon weg: nächster Lauf.
            }
        }
        return new HousekeepingStepResult(deleted);
    }
}
