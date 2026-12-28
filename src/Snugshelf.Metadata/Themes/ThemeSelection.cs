using Snugshelf.Core.Entities;

namespace Snugshelf.Metadata.Themes;

/// <summary>
/// Which theme variant a user hears (D162), pure. Option off: original language, then language <c>null</c>, then the user
/// language, then any; option on: user language, original language, <c>null</c>, any. An unknown original language
/// skips its step. Within a step local before downloaded, then the source order, then language and id.
/// <see cref="ThemeState.Missing"/> rows are never selected.
/// </summary>
public static class ThemeSelection
{
    public static ItemTheme? Select(
        IEnumerable<ItemTheme> rows, string? originalLanguage, string userLanguage, bool ownLanguage, IReadOnlyList<string> sourceOrder)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(userLanguage);
        ArgumentNullException.ThrowIfNull(sourceOrder);
        var playable = rows.Where(r => ThemeService.Playable(r.State))
            .OrderBy(r => r.State != ThemeState.Local)
            .ThenBy(r => SourceRank(r.SourceName, sourceOrder))
            .ThenBy(r => r.Language is not null).ThenBy(r => r.Language, StringComparer.Ordinal)
            .ThenBy(r => r.Id)
            .ToList();
        if (playable.Count == 0)
            return null;
        foreach (var language in Steps(originalLanguage, userLanguage, ownLanguage))
        {
            if (playable.FirstOrDefault(r => r.Language == language) is { } found)
                return found;
        }
        return playable[0];
    }

    private static IEnumerable<string?> Steps(string? original, string user, bool ownLanguage)
    {
        if (ownLanguage)
            yield return user;
        if (original is not null)
            yield return original;
        yield return null;
        if (!ownLanguage)
            yield return user;
    }

    private static int SourceRank(string sourceName, IReadOnlyList<string> sourceOrder)
    {
        if (sourceName == ItemTheme.LocalSourceName)
            return -1;
        var registered = ItemTheme.IsTvThemes(sourceName) ? ItemTheme.TvThemesSourceName : sourceName;
        for (var i = 0; i < sourceOrder.Count; i++)
        {
            if (string.Equals(sourceOrder[i], registered, StringComparison.Ordinal))
                return i;
        }
        return int.MaxValue;
    }
}
