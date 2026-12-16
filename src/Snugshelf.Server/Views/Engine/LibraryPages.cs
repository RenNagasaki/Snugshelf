using Snugshelf.Core.Libraries;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// Which libraries have views (VIEWS.md 8.2, decision 2026-12-16, as the WebUI's <c>hasLibraryPage</c>): clip libraries
/// hold Live TV filler only, so they get no <c>library:&lt;id&gt;</c> root entry, and <c>library/{id}</c> and every
/// sub-route of one answer 404 <c>view.not_found</c> before any builder runs.
/// </summary>
public static class LibraryPages
{
    public static bool Has(string libraryType) => !string.Equals(libraryType, LibraryTypeNames.Clips, StringComparison.Ordinal);
}
