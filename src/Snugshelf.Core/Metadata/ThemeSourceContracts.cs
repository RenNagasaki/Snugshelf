namespace Snugshelf.Core.Metadata;

/// <summary>
/// What a theme source is asked for (D162), 1:1 with the addon contract's <c>ThemeQuery</c>, so <c>Snugshelf.Metadata</c>
/// never references the addon assembly.
/// </summary>
/// <param name="ContentKind"><see cref="ThemeContentKinds.Movie"/> or <see cref="ThemeContentKinds.Series"/>.</param>
/// <param name="ExternalIds">Provider to id (<c>tmdb</c>, <c>tvdb</c>, <c>imdb</c>).</param>
/// <param name="OriginalLanguage">ISO 639-1, <c>null</c> = unknown.</param>
public sealed record ThemeSourceQuery(
    string ContentKind,
    string Title,
    int? Year,
    IReadOnlyDictionary<string, string> ExternalIds,
    string? OriginalLanguage);

/// <summary>A theme a source offers, 1:1 with the addon contract's <c>ThemeCandidate</c>.</summary>
/// <param name="Language">ISO 639-1, <c>null</c> = unknown.</param>
/// <param name="MediaType"><c>audio/mpeg</c>, <c>audio/mp4</c> or <c>audio/ogg</c>.</param>
public sealed record ThemeSourceCandidate(Uri Url, string? Language, string MediaType);

/// <summary>One registered theme source.</summary>
/// <param name="Name">The stored <c>ItemTheme.SourceName</c>: <c>snugshelf:tvthemes</c> or <c>&lt;addonId&gt;:&lt;name&gt;</c>.</param>
public sealed record ThemeSourceEntry(
    string Name,
    Func<ThemeSourceQuery, CancellationToken, Task<IReadOnlyList<ThemeSourceCandidate>>> FindAsync);

/// <summary>
/// The theme sources in query order (D162): built-in <c>snugshelf:tvthemes</c> first, then addon sources by addon id,
/// then registration order. Asked per use: an addon disabled since the start (still loaded until the restart) is absent,
/// so the next refresh drops its rows. The built-in source is always present.
/// </summary>
public interface IThemeSourceProvider
{
    Task<IReadOnlyList<ThemeSourceEntry>> SourcesAsync(CancellationToken cancellationToken);
}

/// <summary>Values of <see cref="ThemeSourceQuery.ContentKind"/>.</summary>
public static class ThemeContentKinds
{
    public const string Movie = "movie";

    public const string Series = "series";
}
