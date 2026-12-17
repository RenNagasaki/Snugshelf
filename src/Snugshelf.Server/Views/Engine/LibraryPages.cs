using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// Which libraries have views (VIEWS.md 8.2, decision 2026-12-16, as the WebUI's <c>hasLibraryPage</c>): a type that
/// registers kinds but none with <see cref="ItemKindFlags.Listed"/> (clips: Live TV filler only, D165) gets no
/// <c>library:&lt;id&gt;</c> root entry, and <c>library/{id}</c> and every sub-route of one answer 404 <c>view.not_found</c>
/// before any builder runs. A type without registered kinds (YouTube) keeps its pages.
/// </summary>
public static class LibraryPages
{
    public static bool Has(string libraryType, IItemKinds kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var descriptors = kinds.ForLibraryType(libraryType);
        return descriptors.Count == 0 || descriptors.Any(d => d.Flags.HasFlag(ItemKindFlags.Listed));
    }
}
