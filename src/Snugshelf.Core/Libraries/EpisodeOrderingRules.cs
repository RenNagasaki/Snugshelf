using System.Text.Json;
using System.Text.Json.Nodes;

namespace Snugshelf.Core.Libraries;

/// <summary>
/// Episodenordnung einer Serie und Nummerierung der Dateien (D48, D93), einmal für Metadaten und Import. Werte sind
/// neutrale Paare <c>&lt;Anbieter&gt;.&lt;Typ&gt;</c> (<c>tmdb.aired</c>, <c>tvdb.dvd</c>) oder <see cref="File"/>.
/// Gespeichert in <c>Library.Settings</c> (beide Schlüssel) und <c>Item.ExtraJson</c> der Serie (nur
/// <see cref="EpisodeOrderingKey"/>). Ob ein Wechsel die Identität betrifft, entscheidet der Serien-Handler.
/// </summary>
public static class EpisodeOrderingRules
{
    public const string EpisodeOrderingKey = "EpisodeOrdering";
    public const string FileNumberingKey = "FileNumbering";

    /// <summary>The TMDB aired order; the Plex import maps <c>tmdbAiring</c> to it.</summary>
    public const string TmdbAired = "tmdb.aired";

    /// <summary>
    /// Die Nummerierung der Dateien selbst (Staffel und Episode aus dem Dateinamen). Als Episodenordnung: keine Zuordnung zu
    /// Folgen eines Anbieters. Als Nummerierung einer Quell-Episode (<c>SourceEpisode.Numbering</c>): die Nummern stammen
    /// aus den Dateinamen der Quelle und gelten als gleich mit <see cref="FileNumberingKey"/> der Bibliothek (D93).
    /// </summary>
    public const string File = "file";

    /// <summary>Standard von <see cref="FileNumberingKey"/>: Sonarr benennt nach seiner TVDB-Episodenliste.</summary>
    public const string DefaultFileNumbering = "tvdb.aired";

    /// <summary>
    /// Wirksame Ordnung einer Serie: eigene in <c>Item.ExtraJson</c>, sonst die der Bibliothek, sonst
    /// <paramref name="defaultOrdering"/> (<c>IMetadataProviderRegistry.DefaultOrdering</c>, D169 (8)).
    /// </summary>
    public static string Effective(JsonObject? librarySettings, JsonObject? showExtra, string defaultOrdering)
    {
        ArgumentException.ThrowIfNullOrEmpty(defaultOrdering);
        return ReadString(showExtra, EpisodeOrderingKey) ?? ReadString(librarySettings, EpisodeOrderingKey) ?? defaultOrdering;
    }

    /// <summary>Paar, dem die Dateinummern der Bibliothek folgen (<c>Library.Settings.FileNumbering</c>, Standard <see cref="DefaultFileNumbering"/>).</summary>
    public static string FileNumberingOf(JsonObject? librarySettings) =>
        ReadString(librarySettings, FileNumberingKey) ?? DefaultFileNumbering;

    /// <summary>
    /// Paar, dem die externen Episoden-IDs einer Serie in Snugshelf folgen: die wirksame Ordnung, bei <see cref="File"/>
    /// die Nummerierung der Dateien (die IDs stammen dann aus NFOs, die zur Datei gehören).
    /// </summary>
    public static string IdsFollow(string effectiveOrdering, string fileNumbering)
    {
        ArgumentException.ThrowIfNullOrEmpty(effectiveOrdering);
        ArgumentException.ThrowIfNullOrEmpty(fileNumbering);
        return effectiveOrdering == File ? fileNumbering : effectiveOrdering;
    }

    /// <summary>
    /// Folgen Nummern mit <paramref name="numbering"/> derselben Zählung wie die Episoden-Items der Bibliothek? Deren Nummern
    /// sind immer Dateinummern, also gilt <see cref="File"/> und das Paar <paramref name="fileNumbering"/> (D93).
    /// </summary>
    public static bool NumbersComparable(string numbering, string fileNumbering)
    {
        ArgumentException.ThrowIfNullOrEmpty(numbering);
        ArgumentException.ThrowIfNullOrEmpty(fileNumbering);
        return numbering == File || numbering == fileNumbering;
    }

    /// <summary>
    /// Anbieter eines Paars (<c>tmdb</c> bei <c>tmdb.aired</c>, <c>my.prov</c> bei <c>my.prov.aired</c>: Provider-IDs dürfen
    /// Punkte haben, Ordnungsnamen nicht), <c>null</c> bei <see cref="File"/> oder ohne Punkt. Beim
    /// Matching zählt von den eigenen Episoden-IDs nur dieser Anbieter (D93, Re-Review R-M3): IDs anderer Anbieter am selben
    /// Item können einer anderen Ordnung folgen (TMDB-IDs nach TMDB, TVDB-ID aus der Sonarr-NFO nach den Dateien).
    /// </summary>
    public static string? ProviderOf(string pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var dot = pair.LastIndexOf('.');
        return pair == File || dot <= 0 ? null : pair[..dot];
    }

    /// <summary>
    /// Der lokale Name eines Paars (<c>aired</c> bei <c>my.prov.aired</c>), <c>null</c> bei <see cref="File"/> oder ohne Punkt.
    /// </summary>
    public static string? NameOf(string pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var dot = pair.LastIndexOf('.');
        return pair == File || dot <= 0 || dot == pair.Length - 1 ? null : pair[(dot + 1)..];
    }

    /// <summary>Textwert eines Schlüssels, sonst <c>null</c> (auch bei anderem JSON-Typ).</summary>
    public static string? ReadString(JsonObject? settings, string key) =>
        settings?[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
}
