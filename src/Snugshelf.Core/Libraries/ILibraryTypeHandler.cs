using System.Text.Json.Nodes;

namespace Snugshelf.Core.Libraries;

/// <summary>
/// Ein Bibliothekstyp als Plugin (ARCHITECTURE §1, Leitprinzip 2). Der Kern kennt keine typspezifischen Begriffe, er
/// fragt den Handler. Welle 0 legt Identität und die Identitätsfrage aus D48 fest, Scan-Hierarchie und Parser ergänzt
/// der Plan <c>m1-scan</c>.
/// </summary>
public interface ILibraryTypeHandler
{
    /// <summary>Wert aus <see cref="LibraryTypeNames"/>.</summary>
    string LibraryType { get; }

    /// <summary>
    /// Betrifft eine Änderung von <c>Library.Settings</c> die Identität der Items (D48, IMPORT „Neuabgleich“)?
    /// Entscheidet nur der Handler, nicht der Kern.
    /// </summary>
    IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings);

    /// <summary>Dasselbe für die Einstellungen eines Items in <c>Item.ExtraJson</c> (Ordnung je Serie, D48).</summary>
    IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra);
}

/// <summary>Folge einer geänderten Einstellung (D48).</summary>
public enum IdentityImpact
{
    None,

    /// <summary>Direkt ein gebündelter <c>import-rematch</c> (z. B. <c>FileNumbering</c>).</summary>
    Rematch,

    /// <summary>Erst <c>metadata-refresh</c> in der neuen Ordnung, danach <c>ItemIdentityChanged</c> (z. B. <c>EpisodeOrdering</c>).</summary>
    RefreshThenRematch,
}

/// <summary>Die Bibliothekstypen. Ein neuer Typ kommt hierher und bringt seinen Handler mit.</summary>
public static class LibraryTypeNames
{
    public const string Movies = "movies";
    public const string Shows = "shows";
}
