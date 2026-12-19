using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Core.Import;

/// <summary>
/// The kind of a source item, the import's own vocabulary (D165 decision 5, IMPORT.md). Stored as PascalCase text in
/// <c>ImportSourceItem.Kind</c>, answered lowercase by the API; <see cref="Enum.ToString()"/> is the
/// <c>IdentityHash</c> input, so names and values never change.
/// </summary>
public enum ImportItemKind
{
    Movie,
    Show,
    Season,
    Episode,
}

/// <summary>Maps the import vocabulary to the roles of the registered item kinds (D165, IMPORT.md "Matching").</summary>
public static class ImportItemKinds
{
    /// <summary>The role a source item of <paramref name="kind"/> matches.</summary>
    public static ItemKindRole Role(this ImportItemKind kind) => kind switch
    {
        ImportItemKind.Movie => ItemKindRole.Standalone,
        ImportItemKind.Show => ItemKindRole.Series,
        ImportItemKind.Season => ItemKindRole.SeriesGroup,
        ImportItemKind.Episode => ItemKindRole.SeriesEntry,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>
    /// The import kind a registered item kind answers to: <see cref="ImportItemKind.Movie"/> = <c>Standalone</c> with
    /// content kind <c>Movie</c>, the series roles one to one. <c>null</c> for a kind without counterpart (a standalone kind
    /// without content kind, an unregistered kind): such items are never match targets.
    /// </summary>
    public static ImportItemKind? ImportKindOf(this IItemKinds kinds, ItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return kinds.Describe(kind) switch
        {
            { Role: ItemKindRole.Standalone, ContentKind: ContentKind.Movie } => ImportItemKind.Movie,
            { Role: ItemKindRole.Series } => ImportItemKind.Show,
            { Role: ItemKindRole.SeriesGroup } => ImportItemKind.Season,
            { Role: ItemKindRole.SeriesEntry } => ImportItemKind.Episode,
            _ => null,
        };
    }

    /// <summary>The registered item kinds a source item of <paramref name="kind"/> may match, in <see cref="IItemKinds.All"/> order.</summary>
    public static IReadOnlyList<ItemKind> Targets(this IItemKinds kinds, ImportItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        return [.. kinds.All.Where(k => kinds.ImportKindOf(k) == kind)];
    }

    /// <summary>
    /// The export value of a source-only entry (<c>UserExportItem.Kind</c>): the item kind with the same name, so the file
    /// keeps <c>movie</c>, <c>show</c>, <c>season</c> and <c>episode</c>.
    /// </summary>
    public static ItemKind ExportKind(this ImportItemKind kind) => ItemKind.Parse(kind.ToString().ToLowerInvariant());
}
