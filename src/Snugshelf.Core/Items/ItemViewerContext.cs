namespace Snugshelf.Core.Items;

/// <summary>
/// Per-request preferences of the caller beside <see cref="ItemViewer"/> (D162), loaded once per request and never part
/// of the visibility contract: the effective user language (<c>UiLanguages.Effective</c>) and the theme option "prefer
/// theme music in my language".
/// </summary>
public sealed record ItemViewerContext(string Language, bool ThemeOwnLanguage);
