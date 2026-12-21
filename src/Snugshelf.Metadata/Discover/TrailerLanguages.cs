using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// The trailer languages of a viewer (D155 (3)): the audio language of the playback settings when it names a language, the
/// server language, English; the title's original language follows. Ranking: index in that list (no language last), then
/// official, then newest, at most <see cref="MaxTrailers"/>.
/// </summary>
public static class TrailerLanguages
{
    public const int MaxTrailers = 10;

    /// <summary>ISO 639-1 codes, distinct, in preference order. <paramref name="audioLang"/> is ISO 639-2/B as stored in the prefs.</summary>
    public static IReadOnlyList<string> Of(string? audioLang, string serverLanguage)
    {
        ArgumentNullException.ThrowIfNull(serverLanguage);
        List<string> languages = [];
        if (PlaybackLanguages.ToBcp47(audioLang) is { } audio)
            languages.Add(audio);
        languages.Add(MetadataLanguages.Base(serverLanguage));
        languages.Add("en");
        return [.. languages.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The trailers of a title in the order of <paramref name="languages"/>, the original language appended when missing.</summary>
    public static IReadOnlyList<CatalogueVideo> Rank(CatalogueTitleDetails details, IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(languages);
        IReadOnlyList<string> order = details.OriginalLanguage is { } original && !languages.Contains(original, StringComparer.Ordinal)
            ? [.. languages, original]
            : languages;
        return Rank(details.Trailers, order);
    }

    public static IReadOnlyList<CatalogueVideo> Rank(IEnumerable<CatalogueVideo> videos, IReadOnlyList<string> languages)
    {
        ArgumentNullException.ThrowIfNull(videos);
        ArgumentNullException.ThrowIfNull(languages);
        int LanguageRank(string? language)
        {
            if (language is null)
                return languages.Count + 1;
            for (var i = 0; i < languages.Count; i++)
            {
                if (string.Equals(languages[i], language, StringComparison.Ordinal))
                    return i;
            }
            return languages.Count;
        }
        return [.. videos
            .OrderBy(v => LanguageRank(v.Language))
            .ThenByDescending(v => v.Official)
            .ThenByDescending(v => v.PublishedAt ?? DateTimeOffset.MinValue)
            .Take(MaxTrailers)];
    }
}
