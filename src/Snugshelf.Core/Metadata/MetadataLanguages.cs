using System.Text.RegularExpressions;

namespace Snugshelf.Core.Metadata;

/// <summary>
/// Sprache der Metadaten (D120): Bibliothek (<c>Library.Settings.Language</c>) vor Server (<c>ServerSettings.MetadataLanguage</c>)
/// vor <see cref="Default"/>. Fehlt bei TMDB die Übersetzung, gilt Englisch, nicht die Originalsprache.
/// </summary>
public static partial class MetadataLanguages
{
    public const string Default = "en-US";

    public const int MaxLength = 5;

    /// <summary>Sprach-Tag wie TMDB ihn nimmt: <c>de</c> oder <c>de-DE</c>.</summary>
    public static bool IsValid(string? language) => language is not null && Pattern().IsMatch(language);

    public static string Resolve(string? library, string? server) =>
        IsValid(library) ? library! : IsValid(server) ? server! : Default;

    /// <summary>Sprachteil ohne Region: <c>de-DE</c> → <c>de</c>.</summary>
    public static string Base(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        var dash = language.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? language : language[..dash];
    }

    public static bool IsEnglish(string language) => Base(language) == "en";

    [GeneratedRegex("^[a-z]{2}(-[A-Z]{2})?$")]
    private static partial Regex Pattern();
}
