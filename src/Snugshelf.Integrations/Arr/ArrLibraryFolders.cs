using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Integrations.Arr;

/// <summary>A library that is not being deleted, with the *arr kind of its type (<c>null</c> for clips) and its folders.</summary>
public sealed record ArrKindLibrary(Guid LibraryId, ArrKind? Kind, IReadOnlyList<string> Folders);

/// <summary>
/// Libraries by *arr kind (D145). The kind comes from the content kind of the library type
/// (<see cref="LibraryContentKinds"/>) through <see cref="ArrKinds.ForContent"/>; libraries with <c>DeletingAt</c> never
/// count. Replaces the library link of D20 for webhook, coverage, placement and warnings.
/// </summary>
public sealed class ArrLibraryFolders
{
    private readonly IReadOnlyDictionary<string, ContentKind?> kinds;

    public ArrLibraryFolders(IEnumerable<ILibraryTypeHandler> handlers) => kinds = LibraryContentKinds.Map(handlers);

    public ArrKind? KindOf(string libraryType) => ArrKinds.ForContent(kinds.GetValueOrDefault(libraryType));

    /// <summary>Every library without <c>DeletingAt</c>, ordered by id, folders ordered ordinally.</summary>
    public async Task<IReadOnlyList<ArrKindLibrary>> LoadAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var libraries = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null)
            .Select(l => new { l.Id, l.Type }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var folders = await db.LibraryFolders.AsNoTracking()
            .Where(f => db.Libraries.Any(l => l.Id == f.LibraryId && l.DeletingAt == null))
            .Select(f => new { f.LibraryId, f.Path }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var byLibrary = folders.ToLookup(f => f.LibraryId, f => f.Path);
        return
        [
            .. libraries.OrderBy(l => l.Id)
                .Select(l => new ArrKindLibrary(l.Id, KindOf(l.Type), [.. byLibrary[l.Id].Order(StringComparer.Ordinal)])),
        ];
    }

    /// <summary>The folders of all libraries of <paramref name="kind"/>.</summary>
    public static IReadOnlyList<string> FoldersOf(IEnumerable<ArrKindLibrary> libraries, ArrKind kind)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        return [.. libraries.Where(l => l.Kind == kind).SelectMany(l => l.Folders)];
    }

    /// <summary>Does <paramref name="localPath"/> lie in one of <paramref name="folders"/> (or is it one)?</summary>
    public static bool IsUnderAny(string localPath, IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return folders.Any(folder => ArrPaths.IsUnder(localPath, folder));
    }
}
