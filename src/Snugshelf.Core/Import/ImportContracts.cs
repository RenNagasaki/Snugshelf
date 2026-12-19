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

/// <summary>Eine Bibliothek der Quelle. <see cref="Kind"/> ist <see cref="ImportItemKind.Movie"/> oder <see cref="ImportItemKind.Show"/>.</summary>
public sealed record SourceLibrary(string Key, string Name, ImportItemKind Kind, DateTimeOffset? CreatedAt);

/// <summary>Wie vollständig ein Account lesbar ist (IMPORT „Account-Typ → lesbare Felder“).</summary>
public enum SourceAccountAccess
{
    /// <summary>Eigener Zustand und Historie lesbar.</summary>
    Full,

    /// <summary>
    /// Dauerhaft nur die Historie über den Besitzer, Zustand fehlt (z. B. ehemaliger Freund ohne Token): Lese-Lücke, der
    /// Lauf setzt <c>HistoryBaselineAt</c> erst nach <c>confirm-baseline</c>. <c>IHistorySync</c> meldet dafür nichts Eigenes.
    /// </summary>
    HistoryOnly,

    /// <summary>
    /// Heute nicht voll lesbar, die Quelle selbst ist erreichbar (z. B. plex.tv für die Tokens der Home-User aus). Der
    /// Handler liefert wie bei <see cref="HistoryOnly"/>, was über den Besitzer geht. Der Lauf zählt eine Lese-Lücke und
    /// setzt <c>HistoryBaselineAt</c> nicht, auch nicht per Bestätigung (der nächste Lauf holt es nach).
    /// <c>IHistorySync</c> meldet <see cref="HistorySyncOutcome.Unreachable"/>, sobald ein zugeordneter Account so steht (D21).
    /// </summary>
    Unavailable,
}

/// <summary>Ein Account der Quelle für die User-Zuordnung. Name und Mail nur für den Vorschlag, nie gespeichert.</summary>
public sealed record SourceAccount(string Key, string Name, string? Email, SourceAccountAccess Access);

/// <summary>
/// Staffel und Episode einer Episode samt Serien-IDs (D48, D93). Zwei Ordnungen, weil eine Quelle Nummern und eigene
/// Episoden-IDs verschieden zählen kann (Plex: Nummern immer aus dem Dateinamen, IDs nach der Plex-Ordnung).
/// </summary>
/// <param name="Numbering">
/// Wem <see cref="Season"/>/<see cref="Episode"/> folgen: <c>file</c> (<c>EpisodeOrderingRules.File</c>, Dateinummern der
/// Quelle, gleichgesetzt mit <c>FileNumbering</c> der Bibliothek) oder ein Paar wie <c>tvdb.aired</c>. <c>null</c> = unbekannt,
/// dann keine Serien-Schlüssel.
/// </param>
/// <param name="Ordering">
/// Wem die eigenen Episoden-IDs in <see cref="SourceItem.ExternalIds"/> folgen, Paar <c>&lt;Anbieter&gt;.&lt;Typ&gt;</c>.
/// <c>null</c> = nicht abbildbar. Eine eigene ID zählt beim Matching nur, wenn das Paar gleich
/// <c>EpisodeOrderingRules.IdsFollow</c> der Serie ist, sonst zeigte sie auf eine andere Folge als die Datei.
/// </param>
public sealed record SourceEpisode(IReadOnlyDictionary<string, string> ShowExternalIds, int Season, int Episode, string? Numbering, string? Ordering);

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
    ImportItemKind Kind,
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
/// <param name="Counters">Zähler dieser Abfrage für den Bericht, vom Aufrufer angelegt, vom Handler gefüllt (<c>null</c> = keine).</param>
public sealed record StateQuery(
    IReadOnlyCollection<string> LibraryKeys,
    DateTimeOffset? Since = null,
    IReadOnlyCollection<string>? SourceItemKeys = null,
    SourceReadCounters? Counters = null);

/// <summary>
/// Zähler einer Abfrage an die Quelle mit neutralen Namen (Review M3.5 H-3). Je Aufruf ein eigenes Objekt, nie ein
/// Zustand am Handler (Singleton, mehrere Läufe verschiedener Quellen zugleich). Threadsicher.
/// </summary>
public sealed class SourceReadCounters
{
    private long _playsWithoutSourceItem;
    private long _skippedEntries;

    /// <summary>Wiedergaben ohne Quell-Item (z. B. zu gelöschten Items, D91). Kommen nicht in <see cref="ImportedState.Plays"/>.</summary>
    public long PlaysWithoutSourceItem => Interlocked.Read(ref _playsWithoutSourceItem);

    /// <summary>Einträge der Quelle, die der Handler bewusst nicht abbildet (unbekannte Art, fehlende Pflichtfelder).</summary>
    public long SkippedEntries => Interlocked.Read(ref _skippedEntries);

    public void AddPlaysWithoutSourceItem(long count = 1) => Interlocked.Add(ref _playsWithoutSourceItem, count);

    public void AddSkippedEntries(long count = 1) => Interlocked.Add(ref _skippedEntries, count);
}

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

    /// <summary>
    /// Zustände eines Accounts. <paramref name="account"/> stammt immer aus <see cref="GetAccountsAsync"/> derselben
    /// Verbindung im selben Lauf (nie aus <c>ImportAccountMap</c> nachgebaut, sonst fehlt <see cref="SourceAccount.Access"/>).
    /// Zugangsdaten je Account (z. B. Server-Token eines Home-Users) hält der Handler nur im Speicher (Cache je Verbindung mit kurzem Ablauf, z. B. 1 h), nie
    /// in <see cref="SourceAccount"/> und nie im Log. Der Handler verlässt sich nicht auf einen vorherigen
    /// <see cref="GetItemsAsync"/> (Re-Review M3.5 R-H1, <c>IHistorySync</c> nach einem Neustart): Fehlt ihm eine Abbildung
    /// eigener IDs auf <see cref="ImportedState.SourceItemKey"/> für <see cref="StateQuery.LibraryKeys"/> oder
    /// <see cref="StateQuery.SourceItemKeys"/>, holt er sie selbst (Cache je Verbindung erlaubt). Kann er sie nicht holen, wirft
    /// er <see cref="SourceUnavailableException"/>, er meldet nie still weniger Plays.
    /// </summary>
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
/// <param name="ItemLibraryIds">Bibliotheken der <paramref name="ItemIds"/>, ersetzen sie als <paramref name="LibraryIds"/>, wenn die Liste zu lang wird.</param>
public sealed record ImportRematchJobParameters(
    IReadOnlyList<Guid>? ItemIds = null,
    IReadOnlyList<Guid>? LibraryIds = null,
    IReadOnlyList<Guid>? SourceItemIds = null,
    IReadOnlyList<ManualMatchAssignment>? Assignments = null,
    IReadOnlyList<Guid>? ItemLibraryIds = null)
{
    /// <summary>Abgleich nach <c>ItemIdentityChanged</c>, mehr als <see cref="JobParameterLimits.MaxIds"/> Items werden zu ihrer Bibliothek.</summary>
    public static ImportRematchJobParameters ForItems(Guid libraryId, IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        return Bounded(new(ItemIds: [.. itemIds], ItemLibraryIds: [libraryId]));
    }

    /// <summary>Zwei wartende Aufträge zu einem, Listen vereinigt (siehe <see cref="ForItems"/> für die Grenze).</summary>
    public static ImportRematchJobParameters Merge(ImportRematchJobParameters queued, ImportRematchJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        return Bounded(new(
            Union(queued.ItemIds, incoming.ItemIds),
            Union(queued.LibraryIds, incoming.LibraryIds),
            Union(queued.SourceItemIds, incoming.SourceItemIds),
            MergeAssignments(queued.Assignments, incoming.Assignments),
            Union(queued.ItemLibraryIds, incoming.ItemLibraryIds)));
    }

    // Ganze Bibliotheken decken alles ab, was die Items finden (alle Auto-Quell-Items ihrer abgebildeten Quell-Bibliotheken).
    private static ImportRematchJobParameters Bounded(ImportRematchJobParameters parameters) =>
        parameters.ItemIds is { Count: > JobParameterLimits.MaxIds } && parameters.ItemLibraryIds is { Count: > 0 } libraries
            ? parameters with { ItemIds = null, ItemLibraryIds = null, LibraryIds = Union(parameters.LibraryIds, libraries) }
            : parameters;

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
/// Neuabgleichs (nur <see cref="JobId"/>). <see cref="Phase"/> aus <see cref="ImportProgressPhases"/>, <see cref="Counters"/>
/// mit denselben Schlüsseln wie <c>Job.Result</c> des Jobs (Texte <c>jobs.result.*</c>, D98), <see cref="Progress"/> 0 bis 1.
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

/// <summary>
/// Phasen von <see cref="ImportProgressEvent.Phase"/> (D98), Texte unter <c>admin.import.phases.*</c>. Lauf: <see cref="Waiting"/>
/// (Backup, Scans, Lock), <see cref="Read"/> (Quelle lesen), <see cref="Match"/>, <see cref="Write"/> (Batches, auch DryRun),
/// <see cref="Done"/> oder <see cref="Failed"/>. Der Neuabgleich (<c>m35-rematch</c>) nimmt dieselben ab <see cref="Match"/>,
/// eine neue Phase braucht einen Text in beiden Sprachen.
/// </summary>
public static class ImportProgressPhases
{
    public const string Waiting = "waiting";
    public const string Read = "read";
    public const string Match = "match";
    public const string Write = "write";
    public const string Done = "done";
    public const string Failed = "failed";

    public static IReadOnlyList<string> All { get; } = [Waiting, Read, Match, Write, Done, Failed];
}
