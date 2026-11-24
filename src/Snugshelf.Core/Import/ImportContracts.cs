using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Import;

// Verträge des Imports (M3.5 Welle 0, IMPORT.md „Quellen“). Neutral: Keine Quelle (Plex, Jellyfin, Tautulli, Trakt, Datei)
// kommt hier mit eigenen Begriffen vor. Schlüssel der Quelle sind undurchsichtiger Text, den der Quell-Handler baut
// (SourceItemKey D91, SourceKey D90). Zeitpunkte auf ganze Sekunden, Bewertungen 0 bis 100 (DATA_MODEL „Bewertungen“).

/// <summary>Plattform des Quell-Servers, bestimmt die Pfad-Normalisierung (IMPORT „Pfade je Plattform“).</summary>
public enum SourcePlatform
{
    /// <summary>Linux, Synology und andere: <c>/</c>, case-sensitiv.</summary>
    Posix,

    /// <summary><c>\</c>, Laufwerk oder UNC, case-insensitiv.</summary>
    Windows,

    /// <summary><c>/</c>, standardmäßig case-insensitiv.</summary>
    MacOs,
}

/// <summary>Verbindung zu einer Quelle, entschlüsselt aus <c>ImportSource.ConfigEncrypted</c> (nie an Clients, nie ins Log).</summary>
public sealed record SourceConnection(Uri Url, string? Token);

/// <summary>Ergebnis von <see cref="IWatchHistorySource.TestAsync"/>.</summary>
/// <param name="SourceInstanceKey">Stabiler Schlüssel der Instanz (D46), wird mit dem gespeicherten verglichen.</param>
public sealed record SourceInfo(
    string SourceInstanceKey,
    string? Version,
    SourcePlatform Platform,
    IReadOnlyList<SourceLibrary> Libraries);

/// <summary>Eine Bibliothek der Quelle. <see cref="Kind"/> ist <see cref="ItemKind.Movie"/> oder <see cref="ItemKind.Show"/>.</summary>
public sealed record SourceLibrary(string Key, string Name, ItemKind Kind, DateTimeOffset? CreatedAt);

/// <summary>Wie vollständig ein Account lesbar ist (IMPORT „Account-Typ → lesbare Felder“).</summary>
public enum SourceAccountAccess
{
    /// <summary>Eigener Zustand und Historie lesbar.</summary>
    Full,

    /// <summary>Nur die Historie über den Besitzer, Zustand fehlt (Lese-Lücke, <c>confirm-baseline</c>).</summary>
    HistoryOnly,
}

/// <summary>Ein Account der Quelle für die User-Zuordnung. Name und Mail nur für den Vorschlag, nie gespeichert.</summary>
public sealed record SourceAccount(string Key, string Name, string? Email, SourceAccountAccess Access);

/// <summary>Staffel und Episode einer Episode samt Serien-IDs und Episodenordnung der Quelle (D48).</summary>
/// <param name="Ordering">Neutrales Paar <c>&lt;Anbieter&gt;.&lt;Typ&gt;</c> (z. B. <c>tvdb.aired</c>), <c>null</c> = nicht abbildbar → <c>Conflict</c>.</param>
public sealed record SourceEpisode(IReadOnlyDictionary<string, string> ShowExternalIds, int Season, int Episode, string? Ordering);

/// <summary>
/// Ein Item aus der Bibliotheksabfrage (<see cref="IWatchHistorySource.GetItemsAsync"/>), das Quell-Abbild (D40). Nur
/// diese Abfrage schreibt das Abbild eines <c>ImportSourceItem</c>.
/// </summary>
/// <param name="ExternalIds">Provider (<c>tmdb</c>, <c>tvdb</c>, <c>imdb</c>) → Wert.</param>
/// <param name="Path">Roher Pfad, wie die Quelle ihn sieht.</param>
/// <param name="AddedAtReliable">Fundzeitpunkt der Quelle (<c>true</c>) oder übernommene Dateizeit (D92).</param>
public sealed record SourceItem(
    string Key,
    string LibraryKey,
    ItemKind Kind,
    IReadOnlyDictionary<string, string> ExternalIds,
    SourceEpisode? Episode,
    string? Path,
    string? Title,
    int? Year,
    DateTimeOffset? AddedAt,
    bool AddedAtReliable);

/// <summary>Eine einzelne Wiedergabe der Quelle (D28). <see cref="SourceKey"/> eindeutig je Quelle und User (D90).</summary>
public sealed record SourcePlay(string SourceKey, DateTimeOffset PlayedAt);

/// <summary>
/// Zustand eines Accounts zu einem Quell-Item (<see cref="IWatchHistorySource.GetStatesAsync"/>). Verweist nur über
/// <see cref="SourceItemKey"/> auf das Abbild (IMPORT „Herkunft des Abbilds“).
/// </summary>
/// <param name="WatchedAt">Letzte Änderung von „gesehen“ in der Quelle, <c>null</c> = unbekannt (setzt nach den Merge-Regeln nie etwas zurück).</param>
/// <param name="Rating">0 bis 100.</param>
public sealed record ImportedState(
    string SourceItemKey,
    bool Watched,
    DateTimeOffset? WatchedAt,
    int PlayCount,
    DateTimeOffset? LastPlayedAt,
    long PositionTicks,
    int? Rating,
    IReadOnlyList<SourcePlay> Plays);

/// <summary>Filter für <see cref="IWatchHistorySource.GetStatesAsync"/> (inkrementell, D21).</summary>
/// <param name="Since">Nur Änderungen und Plays danach, <c>null</c> = alles.</param>
/// <param name="SourceItemKeys">Nur diese Quell-Items (<c>IHistorySync</c>), <c>null</c> = alle der Bibliotheken.</param>
public sealed record StateQuery(IReadOnlyCollection<string> LibraryKeys, DateTimeOffset? Since = null, IReadOnlyCollection<string>? SourceItemKeys = null);

/// <summary>Eine laufende Wiedergabe in der Quelle (D21).</summary>
public sealed record SourceActivity(string AccountKey, string SourceItemKey, long PositionTicks);

/// <summary>
/// Eine Import-Quelle (IMPORT „Quellen“, D11). Je <see cref="SourceType"/> genau eine Implementierung per DI. Nur lesend
/// gegenüber der Quelle. Fehler der Quelle (nicht erreichbar, 401) als <see cref="SourceUnavailableException"/>.
/// </summary>
public interface IWatchHistorySource
{
    /// <summary>Kleinbuchstaben, z. B. <c>plex</c>, gespeichert in <c>ImportSource.Type</c>.</summary>
    string SourceType { get; }

    Task<SourceInfo> TestAsync(SourceConnection connection, CancellationToken cancellationToken);

    IAsyncEnumerable<SourceAccount> GetAccountsAsync(SourceConnection connection, CancellationToken cancellationToken);

    IAsyncEnumerable<SourceItem> GetItemsAsync(SourceConnection connection, SourceLibrary library, CancellationToken cancellationToken);

    IAsyncEnumerable<ImportedState> GetStatesAsync(SourceConnection connection, SourceAccount account, StateQuery query, CancellationToken cancellationToken);

    /// <summary>Laufende Wiedergaben, <c>null</c> = von der Quelle nicht unterstützt (D21).</summary>
    Task<IReadOnlyList<SourceActivity>?> GetActiveSessionsAsync(SourceConnection connection, CancellationToken cancellationToken);
}

/// <summary>Die Quelle ist nicht erreichbar oder lehnt ab. <see cref="Code"/> wird zum Fehlercode (z. B. <c>import.source_unreachable</c>).</summary>
public sealed class SourceUnavailableException : Exception
{
    public SourceUnavailableException()
        : this("import.source_unreachable", "The import source is not reachable.")
    {
    }

    public SourceUnavailableException(string message)
        : this("import.source_unreachable", message)
    {
    }

    public SourceUnavailableException(string message, Exception innerException)
        : base(message, innerException) => Code = "import.source_unreachable";

    public SourceUnavailableException(string code, string message, Exception? innerException = null)
        : base(message, innerException) => Code = code;

    public string Code { get; } = "import.source_unreachable";
}

/// <summary>
/// Übernommener Zustand mit neutralen Namen, gespeichert als <c>ImportRecord.SourceState</c> (DATA_MODEL). Der
/// <c>Hash</c> des Records ist der Hash über diese Form.
/// </summary>
public sealed record ImportedSourceState(
    bool Watched,
    DateTimeOffset? WatchedAt,
    DateTimeOffset? LastPlayedAt,
    int PlayCount,
    long PositionTicks,
    int? Rating)
{
    public static ImportedSourceState From(ImportedState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new(state.Watched, Seconds(state.WatchedAt), Seconds(state.LastPlayedAt), state.PlayCount, state.PositionTicks, state.Rating);
    }

    public string ToJson() => JsonSerializer.Serialize(this, JobJson.Options);

    public static ImportedSourceState? FromJson(string json) => JsonSerializer.Deserialize<ImportedSourceState>(json, JobJson.Options);

    /// <summary>Zeitpunkte auf ganze Sekunden (DATA_MODEL „Import“).</summary>
    public static DateTimeOffset? Seconds(DateTimeOffset? value) =>
        value is { } v ? DateTimeOffset.FromUnixTimeSeconds(v.ToUnixTimeSeconds()) : null;
}

/// <summary>Ergebnis eines inkrementellen Abgleichs je Quelle (DELETION_RULES „Parallelbetrieb“).</summary>
public enum HistorySyncOutcome
{
    /// <summary>Abgeglichen oder ein erfolgreicher Lauf ist jünger als <c>MaxImportAgeHours</c>.</summary>
    Current,

    /// <summary>Quelle (oder ein nötiger Teil, z. B. plex.tv für Home-User) nicht erreichbar: Kandidat bleibt PENDING.</summary>
    Unreachable,

    /// <summary>Ein anderer Lauf hielt den Lock länger als 30 min: Kandidat bleibt PENDING.</summary>
    Busy,
}

/// <summary>Stand einer Quelle mit <c>ParallelMode</c> für die Items eines Löschlaufs.</summary>
public sealed record HistorySyncResult(Guid ImportSourceId, HistorySyncOutcome Outcome, IReadOnlyList<SourceActivityOnItem> Active);

/// <summary>Eine laufende Wiedergabe der Quelle, auf ein Snugshelf-Item abgebildet (nur gematchte Quell-Items).</summary>
public sealed record SourceActivityOnItem(Guid ItemId, Guid? UserId);

/// <summary>
/// Inkrementeller Abgleich vor dem Löschen (D21, DELETION_RULES „Parallelbetrieb“, Implementierung in <c>Import</c> mit
/// derselben Merge-Logik wie der volle Lauf). Ruft der Löschlauf (M4). Prüft jede Quelle mit <c>ParallelMode</c>, die auf
/// eine Bibliothek der Items abgebildet ist, einzeln: jünger als <c>MaxImportAgeHours</c> → nichts, sonst inkrementell
/// für die Quell-Items der Items, unter dem Lock der Quelle (bis zu 30 min Warten), danach laufende Wiedergaben.
/// Archivierte Quellen überspringt er. Keine Quelle → leere Liste.
/// </summary>
public interface IHistorySync
{
    Task<IReadOnlyList<HistorySyncResult>> SyncItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
}

/// <summary>
/// Parameter von <c>import-rematch</c> (ohne Ziel, höchstens einer zugleich unter <c>import-rematch</c>). Wartende
/// Aufträge werden zusammengeführt (Review Restplan M-10, IMPORT „Ablauf“: die Events eines Scans je Bibliothek in einem Job).
/// </summary>
/// <param name="ItemIds">Items mit geänderter Identität (<c>ItemIdentityChanged</c>).</param>
/// <param name="LibraryIds">Ganze Bibliotheken (Episodenordnung oder <c>FileNumbering</c> umgestellt, D48).</param>
/// <param name="SourceItemIds">Quell-Items nach <c>DELETE …/match</c> (automatisch neu abgleichen, D49).</param>
/// <param name="Assignments">Manuelle Zuordnungen (<c>PUT …/match</c>, Sammel-Route), der spätere Auftrag gewinnt je Quell-Item.</param>
public sealed record ImportRematchJobParameters(
    IReadOnlyList<Guid>? ItemIds = null,
    IReadOnlyList<Guid>? LibraryIds = null,
    IReadOnlyList<Guid>? SourceItemIds = null,
    IReadOnlyList<ManualMatchAssignment>? Assignments = null)
{
    public static ImportRematchJobParameters Merge(ImportRematchJobParameters queued, ImportRematchJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        return new(
            Union(queued.ItemIds, incoming.ItemIds),
            Union(queued.LibraryIds, incoming.LibraryIds),
            Union(queued.SourceItemIds, incoming.SourceItemIds),
            MergeAssignments(queued.Assignments, incoming.Assignments));
    }

    public static string MergeJson(string queued, string incoming) =>
        JsonSerializer.Serialize(Merge(Read(queued), Read(incoming)), JobJson.Options);

    private static ImportRematchJobParameters Read(string json) =>
        JsonSerializer.Deserialize<ImportRematchJobParameters>(json, JobJson.Options) ?? new ImportRematchJobParameters();

    private static List<Guid>? Union(IReadOnlyList<Guid>? a, IReadOnlyList<Guid>? b) =>
        a is null && b is null ? null : [.. (a ?? []).Union(b ?? [])];

    private static List<ManualMatchAssignment>? MergeAssignments(IReadOnlyList<ManualMatchAssignment>? a, IReadOnlyList<ManualMatchAssignment>? b)
    {
        if (a is null && b is null)
            return null;
        var byKey = new Dictionary<Guid, ManualMatchAssignment>();
        foreach (var assignment in (a ?? []).Concat(b ?? []))
            byKey[assignment.SourceItemId] = assignment;
        return [.. byKey.Values];
    }
}

/// <summary>Eine manuelle Zuordnung (D49): <see cref="ItemId"/> bestätigt, <c>null</c> = bewusst ohne Treffer.</summary>
public sealed record ManualMatchAssignment(Guid SourceItemId, Guid? ItemId);

/// <summary>
/// Client-Event <c>import-progress</c> (nur Admins): Phase und Zähler eines Laufs (<see cref="RunId"/> gesetzt) oder eines
/// Neuabgleichs (nur <see cref="JobId"/>). <see cref="Counters"/> mit neutralen Namen (<c>imported</c>, <c>unchanged</c>,
/// <c>unmatched</c>, <c>conflicts</c>, <c>parkedEvents</c> …), <see cref="Progress"/> 0 bis 1.
/// </summary>
public sealed record ImportProgressEvent(
    Guid JobId,
    Guid? RunId,
    Guid? ImportSourceId,
    string Phase,
    double Progress,
    IReadOnlyDictionary<string, long> Counters) : Events.IClientEvent
{
    public string EventType => Events.ClientEventTypes.ImportProgress;

    public object Data => new { jobId = JobId, runId = RunId, importSourceId = ImportSourceId, phase = Phase, progress = Progress, counters = Counters };
}
