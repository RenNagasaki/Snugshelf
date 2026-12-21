using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Core.Libraries;

/// <summary>
/// Ein Bibliothekstyp als Plugin (ARCHITECTURE §1, Leitprinzip 2). Der Kern kennt keine typspezifischen Begriffe, er
/// fragt den Handler. Welle 0 legt Identität und die Identitätsfrage aus D48 fest, der Plan <c>m1-scan</c> die
/// Einordnung einer Datei in die Hierarchie (<see cref="ParsePath"/>). Since contract 1.3.0 every handler is the host
/// adapter over a contract library type (built-in or addon), reached only through <see cref="ILibraryTypeRegistry"/>.
/// </summary>
public interface ILibraryTypeHandler
{
    /// <summary>The type name as stored in <c>Library.Type</c>.</summary>
    string LibraryType { get; }

    /// <summary>The addon that registers the type, <c>null</c> for a built-in type.</summary>
    string? AddonId => null;

    /// <summary>
    /// Betrifft eine Änderung von <c>Library.Settings</c> die Identität der Items (D48, IMPORT „Neuabgleich“)?
    /// Entscheidet nur der Handler, nicht der Kern.
    /// </summary>
    IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings);

    /// <summary>Dasselbe für die Einstellungen eines Items in <c>Item.ExtraJson</c> (Ordnung je Serie, D48).</summary>
    IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra);

    /// <summary>
    /// Ordnet eine Datei in die Hierarchie ein (ARCHITECTURE §5 „Parse“). <paramref name="relativePath"/> ist relativ zum
    /// Bibliotheksordner, Trenner immer <c>/</c>. <c>null</c>: keine Mediendatei dieses Typs (Untertitel, NFO, Extras,
    /// Samples) oder nicht einzuordnen. Reine Funktion ohne Dateizugriff, deshalb über die Parser-Tabelle testbar.
    /// Throws <see cref="LibraryPathParseException"/> when the type failed or answered an invalid chain: a scan error
    /// for that file only.
    /// </summary>
    ParsedMediaPath? ParsePath(string relativePath);

    /// <summary>The first problem of the library settings of this type, <c>null</c> when they are valid.</summary>
    SettingsError? ValidateLibrarySettings(JsonObject settings) => null;

    /// <summary>The first problem of the settings of an item of <paramref name="kind"/>, <c>null</c> when they are valid.</summary>
    SettingsError? ValidateItemSettings(ItemKind kind, JsonObject settings) => null;

    /// <summary>Libraries of this type have folders (D155); without, <c>library.folders_required</c> does not apply.</summary>
    bool HasFolders => true;

    /// <summary>
    /// Libraries of this type hold items (D155). Without, scan, refresh and trickplay are refused with
    /// <c>library.no_items</c> and no trigger starts them; the type serves its own pages (YouTube).
    /// </summary>
    bool HasItems => true;

    /// <summary>
    /// The item kinds libraries of this type hold, each with its neutral role, flags and content kind (D165). Core
    /// features decide by these, never by kind or type name. Empty for a type without items.
    /// </summary>
    IReadOnlyList<ItemKindDescriptor> Kinds => [];

    /// <summary>
    /// The metadata provider ids of a library of this type without the setting <c>MetadataProviders</c>, in order (D169 (4));
    /// the host drops ids at freeze that are not registered or serve no kind of the type.
    /// </summary>
    IReadOnlyList<string> DefaultMetadataProviders => [];
}

/// <summary>
/// Ergebnis von <see cref="ILibraryTypeHandler.ParsePath"/>. <see cref="Hierarchy"/> läuft von oben (Film bzw. Serie)
/// bis zum Item, das die Datei trägt (Film bzw. Episode).
/// </summary>
/// <param name="Hierarchy">Von oben nach unten, mindestens ein Eintrag.</param>
/// <param name="AnchorKey">
/// Erkennt das oberste Item unter Geschwistern desselben Bibliotheksordners wieder, unabhängig von Titeln, die der
/// Metadaten-Abgleich später ändert (z. B. der Ordner der Serie). Gleicher Schlüssel = gleiches oberstes Item.
/// </param>
/// <param name="VersionName">Name der <c>MediaVersion</c> aus dem Dateinamen (<c>Film (2010) - 4K.mkv</c> → <c>4K</c>).</param>
/// <param name="PartNumber">
/// Teil einer mehrteiligen Version (<c>Film (2010) - cd2.mkv</c> → 2, D88), <c>null</c> = die Datei ist die ganze Version.
/// </param>
/// <param name="StackKey">
/// Mit <see cref="PartNumber"/>: gleicher Schlüssel unter demselben Item = Teile derselben Version (Ordner, Dateiname ohne
/// Teil-Angabe, Endung). Sonst <c>null</c>.
/// </param>
public sealed record ParsedMediaPath(
    IReadOnlyList<ParsedItem> Hierarchy,
    string AnchorKey,
    string? VersionName = null,
    int? PartNumber = null,
    string? StackKey = null);

/// <summary>
/// A file the library type could not place (ADDONS.md 2.1 "item writer", work package decision 8): the type threw or
/// answered a level chain other than one standalone level or series &gt; series group &gt; series entry. The scan
/// counts it as an error of that file and imports the others.
/// </summary>
public sealed class LibraryPathParseException(string? addonId, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The addon of the library type, <c>null</c> for a built-in type.</summary>
    public string? AddonId { get; } = addonId;
}

/// <summary>Keys of <see cref="ParsedItem.Extra"/> the core reads.</summary>
public static class ParsedItemExtras
{
    /// <summary>The last number of an entry that spans several (a double episode), stored in <c>Item.ExtraJson</c>.</summary>
    public const string IndexNumberEnd = "IndexNumberEnd";
}

/// <summary>Eine Ebene der Hierarchie, wie sie der Pfad nennt.</summary>
/// <param name="Kind">Art des Items.</param>
/// <param name="Title">Titel aus dem Pfad, der Metadaten-Abgleich ersetzt ihn später.</param>
/// <param name="Year">Jahr aus dem Pfad.</param>
/// <param name="IndexNumber">Folge in der Staffel bzw. Staffelnummer.</param>
/// <param name="ParentIndexNumber">Staffel einer Episode.</param>
/// <param name="ExternalIds">IDs aus Tags wie <c>{tmdb-12345}</c>, Schlüssel = Anbieter in Kleinbuchstaben. Nur Hinweise für den Match.</param>
/// <param name="Extra">Typspezifisches für <c>Item.ExtraJson</c> (z. B. <c>IndexNumberEnd</c> einer Doppelfolge).</param>
public sealed record ParsedItem(
    ItemKind Kind,
    string Title,
    int? Year = null,
    int? IndexNumber = null,
    int? ParentIndexNumber = null,
    IReadOnlyDictionary<string, string>? ExternalIds = null,
    IReadOnlyDictionary<string, int>? Extra = null);

/// <summary>Folge einer geänderten Einstellung (D48).</summary>
public enum IdentityImpact
{
    None,

    /// <summary>Direkt ein gebündelter <c>import-rematch</c> (z. B. <c>FileNumbering</c>).</summary>
    Rematch,

    /// <summary>Erst <c>metadata-refresh</c> in der neuen Ordnung, danach <c>ItemIdentityChanged</c> (z. B. <c>EpisodeOrdering</c>).</summary>
    RefreshThenRematch,
}

/// <summary>
/// The content kind of a library type (D165 (3)): the single content kind of its top-level kinds. A type with none, or
/// with more than one, has no content kind, so no media manager covers its libraries.
/// </summary>
public static class LibraryContentKinds
{
    public static ContentKind? Of(ILibraryTypeHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var kinds = handler.Kinds.Where(k => k.Role.IsTopLevel() && k.ContentKind is not null).Select(k => k.ContentKind!.Value).Distinct().ToList();
        return kinds.Count == 1 ? kinds[0] : null;
    }
}

/// <summary>The built-in library types of the video code (names stay until the video addon plan, D168 (3)).</summary>
public static class LibraryTypeNames
{
    public const string Movies = "movies";
    public const string Shows = "shows";
    public const string Clips = "clips";
    public const string YouTube = "youtube";
}
