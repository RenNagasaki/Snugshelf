using System.Globalization;
using Snugshelf.Core.Import;
using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Import.Plex;

/// <summary>
/// Reine Abbildung von Plex-Werten auf die neutralen Verträge (IMPORT „Plex-Quelle“, „Vorab-Ermittlung“). Plex-Begriffe
/// kommen nur hier und im Handler vor, nie im Kern.
/// </summary>
public static class PlexMapping
{
    /// <summary>Lokale Account-ID des Server-Besitzers (IMPORT „Account-Typ → lesbare Felder“).</summary>
    public const string OwnerAccountKey = "1";

    private const string LocalGuidPrefix = "local://";
    private const string HistoryKeyPrefix = "/status/sessions/history/";

    /// <summary>
    /// <c>SourceItemKey</c> nach D91: <c>&lt;librarySectionID&gt;:&lt;guid&gt;</c> für jede <c>guid</c> außer <c>local://</c>,
    /// sonst <c>rk:&lt;ratingKey&gt;</c>. <c>null</c>, wenn beides fehlt.
    /// </summary>
    public static string? SourceItemKey(string sectionId, string? guid, string? ratingKey)
    {
        ArgumentNullException.ThrowIfNull(sectionId);
        if (!string.IsNullOrEmpty(guid) && !guid.StartsWith(LocalGuidPrefix, StringComparison.Ordinal))
            return sectionId + ":" + guid;
        return string.IsNullOrEmpty(ratingKey) ? null : "rk:" + ratingKey;
    }

    /// <summary>
    /// <c>SourceKey</c> nach D90: Zahl hinter <c>/status/sessions/history/</c> plus <c>viewedAt</c> in Unix-Sekunden.
    /// <c>null</c>, wenn <paramref name="historyKey"/> keine Zahl trägt.
    /// </summary>
    public static string? SourceKey(string? historyKey, long viewedAt)
    {
        if (string.IsNullOrEmpty(historyKey))
            return null;
        var number = historyKey.StartsWith(HistoryKeyPrefix, StringComparison.Ordinal) ? historyKey[HistoryKeyPrefix.Length..] : historyKey;
        if (number.Length == 0 || !number.All(char.IsAsciiDigit))
            return null;
        return number + ":" + viewedAt.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Externe IDs aus <c>Guid[]</c> (<c>imdb://</c>, <c>tmdb://</c>, <c>tvdb://</c>, neue Agenten) und, wenn diese fehlen,
    /// aus einer alten <c>com.plexapp.agents.*</c>-<c>guid</c>. Alte Episoden-GUIDs der Form <c>&lt;Serie&gt;/&lt;Staffel&gt;/&lt;Episode&gt;</c>
    /// tragen keine eigene Episoden-ID und ergeben nichts.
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
            if (provider is "imdb" or "tmdb" or "tvdb" && value.Length > 0)
                ids.TryAdd(provider, value);
        }
        if (ids.Count == 0 && LegacyId(guid) is { } legacy)
            ids[legacy.Provider] = legacy.Value;
        return ids;
    }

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
        return provider is null || value.Length == 0 || value.Contains('/', StringComparison.Ordinal) ? null : (provider, value);
    }

    private static string StripQuery(string value)
    {
        var query = value.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? value : value[..query];
    }

    /// <summary>
    /// <c>SeasonType</c> bzw. <c>showOrdering</c> → Paar (IMPORT „Episodenordnung“): <c>tmdbAiring</c> → <c>tmdb.aired</c>,
    /// <c>aired</c>/<c>tvdbAiring</c> → <c>tvdb.aired</c>, <c>tvdbDvd</c> → <c>tvdb.dvd</c>, <c>tvdbAbsolute</c> →
    /// <c>tvdb.absolute</c>, sonst <c>null</c> (z. B. <c>tmdbGroup-…</c>).
    /// </summary>
    public static string? Ordering(string? seasonType) => seasonType switch
    {
        "tmdbAiring" => ReservedProviders.TmdbAiredOrdering,
        "aired" or "tvdbAiring" => "tvdb.aired",
        "tvdbDvd" => "tvdb.dvd",
        "tvdbAbsolute" => "tvdb.absolute",
        _ => null,
    };

    /// <summary>Plattform aus <c>GET /</c> (<c>platform</c>): <c>Windows</c>, <c>MacOSX</c>, sonst Posix.</summary>
    public static SourcePlatform Platform(string? platform) => platform switch
    {
        "Windows" => SourcePlatform.Windows,
        "MacOSX" => SourcePlatform.MacOs,
        _ => SourcePlatform.Posix,
    };

    /// <summary><c>userRating</c> (0 bis 10) → 0 bis 100.</summary>
    public static int? Rating(double? userRating) =>
        userRating is { } r ? Math.Clamp((int)Math.Round(r * 10, MidpointRounding.AwayFromZero), 0, 100) : null;

    /// <summary>Millisekunden (<c>viewOffset</c>) → Ticks.</summary>
    public static long Ticks(long? milliseconds) => milliseconds is { } ms && ms > 0 ? ms * TimeSpan.TicksPerMillisecond : 0;

    /// <summary>
    /// D92: Plex-<c>addedAt</c> vor dem <c>createdAt</c> der Bibliothek stammt aus der Dateizeit des ersten Scans (nicht
    /// belastbar), sonst ist es der Fundzeitpunkt. Ohne <c>createdAt</c> nicht belastbar.
    /// </summary>
    public static bool AddedAtReliable(DateTimeOffset? addedAt, DateTimeOffset? libraryCreatedAt) =>
        addedAt is { } added && libraryCreatedAt is { } created && added >= created;
}
