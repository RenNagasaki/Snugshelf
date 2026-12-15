namespace Snugshelf.Addons.Abstractions.Themes;

/// <summary>
/// A theme music source (contract 1.1.0, D162), registered with <c>IAddonBuilder.AddThemeSource</c> and listed in the
/// manifest's <c>contributes.themeSources</c>. The host asks it during a metadata refresh of a movie or show, outside any
/// core transaction, with a time limit of 10 seconds; an exception or the time limit keeps the rows the source gave
/// before. The host downloads the candidates itself (at most 10 MiB, media type checked) and keeps per language at most
/// the first candidate whose language is <c>null</c>, the original language or a UI language.
/// </summary>
public interface IThemeSource
{
    /// <summary>The themes this source offers for <paramref name="query"/>; an empty list removes the source's rows of the item.</summary>
    Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken);
}

/// <summary>What a theme source is asked for.</summary>
/// <param name="ContentKind"><see cref="ThemeContentKind.Movie"/> or <see cref="ThemeContentKind.Series"/>.</param>
/// <param name="ExternalIds">Provider to id, for example <c>tmdb</c>, <c>tvdb</c>, <c>imdb</c>.</param>
/// <param name="OriginalLanguage">ISO 639-1 of the original language, <c>null</c> = unknown.</param>
public sealed record ThemeQuery(
    string ContentKind,
    string Title,
    int? Year,
    IReadOnlyDictionary<string, string> ExternalIds,
    string? OriginalLanguage);

/// <summary>A theme a source offers.</summary>
/// <param name="Url">Absolute http or https URL the host downloads.</param>
/// <param name="Language">ISO 639-1, <c>null</c> = unknown.</param>
/// <param name="MediaType"><c>audio/mpeg</c>, <c>audio/mp4</c> or <c>audio/ogg</c>; other types are skipped.</param>
public sealed record ThemeCandidate(Uri Url, string? Language, string MediaType);

/// <summary>Values of <see cref="ThemeQuery.ContentKind"/>.</summary>
public static class ThemeContentKind
{
    public const string Movie = "movie";

    public const string Series = "series";
}
