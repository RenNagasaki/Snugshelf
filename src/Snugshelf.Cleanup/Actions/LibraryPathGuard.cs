using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Cleanup.Actions;

/// <summary>
/// Sicherheitsnetz der Lösch-Regeln (DELETION_RULES §Sicherheitsnetze, Review H-3, M-8): Gelöscht, verschoben oder
/// wiederhergestellt wird nur unterhalb eines Bibliotheksordners, kanonisch geprüft und ohne Symlinks. Eine Stelle für
/// Löschen, Papierkorb, Wiederherstellen, <c>trash-purge</c> und den *arr-Abgleich.
/// </summary>
public interface ILibraryPathGuard
{
    /// <summary>
    /// Kanonischer Pfad, wenn <paramref name="path"/> absolut ist, keine <c>.</c>/<c>..</c>-Segmente hat, unter einem
    /// Ordner von <paramref name="libraryId"/> liegt und kein Segment unterhalb dieses Ordners ein Symlink ist. Sonst <c>null</c>
    /// (der Aufrufer meldet <c>cleanup.path_outside</c>).
    /// </summary>
    Task<string?> ResolveAsync(Guid libraryId, string path, CancellationToken cancellationToken);
}

public sealed class LibraryPathGuard(IDbContextFactory<SnugshelfDbContext> contexts) : ILibraryPathGuard
{
    public async Task<string?> ResolveAsync(Guid libraryId, string path, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var folders = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => f.Path).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Resolve(folders, path);
    }

    /// <summary>Die reine Prüfung gegen gegebene Ordner (Tests, Aufrufer mit schon geladenen Ordnern).</summary>
    public static string? Resolve(IReadOnlyCollection<string> folders, string? path)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (LocalPaths.NormalizeLocal(path) is not { } local)
            return null;
        foreach (var folder in folders)
        {
            if (LocalPaths.NormalizeLocal(folder) is not { } root || local == root || !LocalPaths.IsUnder(local, root))
                continue;
            var current = root;
            foreach (var segment in local[(root.Length + 1)..].Split('/'))
            {
                current = current + "/" + segment;
                FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                if (info.Exists && info.LinkTarget is not null)
                    return null;
            }
            return local;
        }
        return null;
    }
}
