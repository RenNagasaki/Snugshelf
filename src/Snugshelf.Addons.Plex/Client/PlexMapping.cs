using System.Globalization;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>Pure mapping of Plex values onto the import contract (IMPORT "Plex source", "Preliminary findings").</summary>
internal static class PlexMapping
{
    /// <summary>The local account id of the server owner (IMPORT "Account type to readable fields").</summary>
    public const string OwnerAccountKey = "1";

    /// <summary><see cref="ImportEpisode.Numbering"/> of Plex episodes: the numbers of the file. The host's own value.</summary>
    public const string FileNumbering = "file";

    /// <summary>The stored ordering the host reserves for the TMDB aired order.</summary>
    public const string TmdbAiredOrdering = "tmdb.aired";

    private const string LocalGuidPrefix = "local://";
    private const string HistoryKeyPrefix = "/status/sessions/history/";

    /// <summary>
    /// The item key of D91: <c>&lt;librarySectionID&gt;:&lt;guid&gt;</c> for every <c>guid</c> but <c>local://</c>, else
    /// <c>rk:&lt;ratingKey&gt;</c>. <c>null</c> without both, or when the key breaks <see cref="ImportRules"/>; an unusable
    /// <c>guid</c> never falls back to the <c>ratingKey</c>.
    /// </summary>
    public static string? SourceItemKey(string sectionId, string? guid, string? ratingKey)
    {
        ArgumentNullException.ThrowIfNull(sectionId);
        if (!string.IsNullOrEmpty(guid) && !guid.StartsWith(LocalGuidPrefix, StringComparison.Ordinal))
            return PlexValues.ItemKey(sectionId + ":" + guid);
        return string.IsNullOrEmpty(ratingKey) ? null : PlexValues.ItemKey("rk:" + ratingKey);
    }

    /// <summary>
    /// The play key of D90: the number after <c>/status/sessions/history/</c> plus <c>viewedAt</c> in Unix seconds. <c>null</c>
    /// without a number, for a time out of range, or when the key breaks <see cref="ImportRules"/>.
    /// </summary>
    public static string? SourceKey(string? historyKey, long viewedAt)
    {
        if (string.IsNullOrEmpty(historyKey) || PlexJson.TimeOf(viewedAt) is null)
            return null;
        var number = historyKey.StartsWith(HistoryKeyPrefix, StringComparison.Ordinal) ? historyKey[HistoryKeyPrefix.Length..] : historyKey;
        if (number.Length == 0 || !number.All(char.IsAsciiDigit))
            return null;
        return PlexValues.PlayKey(number + ":" + viewedAt.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The external ids of <c>Guid[]</c> (<c>imdb://</c>, <c>tmdb://</c>, <c>tvdb://</c>, new agents), or of an old
    /// <c>com.plexapp.agents.*</c> <c>guid</c> when there are none. An old episode GUID <c>&lt;show&gt;/&lt;season&gt;/&lt;episode&gt;</c>
    /// has no id of the episode and gives nothing. A value that breaks <see cref="ImportRules"/> is left out.
    /// </summary>
    public static Dictionary<string, string> ExternalIds(string? guid, IEnumerable<string> guidIds)
    {
        ArgumentNullException.ThrowIfNull(guidIds);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in guidIds)
        {
            var separator = id.IndexOf("://", StringComparison.Ordinal);
            if (separator <= 0)
                continue;
            var provider = id[..separator];
            var value = StripQuery(id[(separator + 3)..]);
            if (provider is "imdb" or "tmdb" or "tvdb" && PlexValues.IsExternalId(provider, value))
                ids.TryAdd(provider, value);
        }
        if (ids.Count == 0 && LegacyId(guid) is { } legacy)
            ids[legacy.Provider] = legacy.Value;
        return ids;
    }

    /// <summary>
    /// <c>SeasonType</c> or <c>showOrdering</c> to the ordering (IMPORT "Episode ordering"): <c>tmdbAiring</c> to <c>tmdb.aired</c>,
    /// <c>aired</c>/<c>tvdbAiring</c> to <c>tvdb.aired</c>, <c>tvdbDvd</c> to <c>tvdb.dvd</c>, <c>tvdbAbsolute</c> to
    /// <c>tvdb.absolute</c>, anything else (such as <c>tmdbGroup-...</c>) to <c>null</c>.
    /// </summary>
    public static string? Ordering(string? seasonType) => seasonType switch
    {
        "tmdbAiring" => TmdbAiredOrdering,
        "aired" or "tvdbAiring" => "tvdb.aired",
        "tvdbDvd" => "tvdb.dvd",
        "tvdbAbsolute" => "tvdb.absolute",
        _ => null,
    };

    /// <summary>The platform of <c>GET /</c> as a value of <see cref="ImportRules.Platforms"/>.</summary>
    public static string Platform(string? platform) => platform switch
    {
        "Windows" => ImportRules.Windows,
        "MacOSX" => ImportRules.MacOs,
        _ => ImportRules.Posix,
    };

    /// <summary><c>userRating</c> (0 to 10) to 0 to 100.</summary>
    public static int? Rating(double? userRating) =>
        userRating is { } r && !double.IsNaN(r) ? (int)Math.Round(Math.Clamp(r * 10, 0, 100), MidpointRounding.AwayFromZero) : null;

    /// <summary>Milliseconds (<c>viewOffset</c>) to ticks, at most <see cref="long.MaxValue"/>.</summary>
    public static long Ticks(long? milliseconds) => milliseconds switch
    {
        null or <= 0 => 0,
        > long.MaxValue / TimeSpan.TicksPerMillisecond => long.MaxValue,
        { } ms => ms * TimeSpan.TicksPerMillisecond,
    };

    /// <summary>
    /// D92: an <c>addedAt</c> before the library's <c>createdAt</c> comes from the file time of the first scan (not reliable),
    /// else it is the time Plex found the file. Not reliable without <c>createdAt</c>.
    /// </summary>
    public static bool AddedAtReliable(DateTimeOffset? addedAt, DateTimeOffset? libraryCreatedAt) =>
        addedAt is { } added && libraryCreatedAt is { } created && added >= created;

    private static (string Provider, string Value)? LegacyId(string? guid)
    {
        const string Prefix = "com.plexapp.agents.";
        if (guid is null || !guid.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var rest = guid[Prefix.Length..];
        var separator = rest.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0)
            return null;
        var provider = rest[..separator] switch
        {
            "imdb" => "imdb",
            "themoviedb" => "tmdb",
            "thetvdb" => "tvdb",
            _ => null,
        };
        var value = StripQuery(rest[(separator + 3)..]);
        return provider is null || value.Contains('/', StringComparison.Ordinal) || !PlexValues.IsExternalId(provider, value) ? null : (provider, value);
    }

    private static string StripQuery(string value)
    {
        var query = value.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? value : value[..query];
    }
}
