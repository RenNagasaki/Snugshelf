using System.Text.Json;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Jobs;

/// <summary>Alle Job-Arten (DATA_MODEL „Job“, vollständig). Neue kommen hierher und nach DATA_MODEL.</summary>
public static class JobKinds
{
    public const string Scan = "scan";
    public const string MetadataRefresh = "metadata-refresh";
    public const string CleanupRun = "cleanup-run";
    public const string ImportRun = "import-run";
    public const string ImportRematch = "import-rematch";
    public const string RebuildPlayCounts = "rebuild-playcounts";
    public const string CleanupImportOrphans = "cleanup-import-orphans";
    public const string Backup = "backup";
    public const string DbMaintenance = "db-maintenance";
    public const string TrashPurge = "trash-purge";
    public const string ImportPurge = "import-purge";
    public const string ItemPurge = "item-purge";
    public const string LibraryDelete = "library-delete";
    public const string Housekeeping = "housekeeping";
    public const string StreamDetails = "stream-details";
    public const string Trickplay = "trickplay";

    /// <summary>Schedule of one channel (LIVE_TV, D136): only <see cref="MergeWhileQueued"/>, not startable by admins.</summary>
    public const string ChannelSchedule = "channel-schedule";

    /// <summary>Daily check of TMDB air dates of shows on watchlists (D155 (e)), notifies <c>episode-aired</c>.</summary>
    public const string EpisodeAirCheck = "episode-air-check";

    /// <summary>
    /// Reads the subscriptions of every active YouTube account link and the RSS feeds of the subscribed channels, stores
    /// seen video ids and notifies about new videos of channels whose bell is on (D164), every 30 minutes.
    /// </summary>
    public const string YouTubeFeeds = "youtube-feeds";

    /// <summary>Daily refresh of the anime id mapping (Fribb/anime-lists, D155 (j)).</summary>
    public const string AnimeMapping = "anime-mapping";

    /// <summary>
    /// Fetches the entries of addon feed sources (contract 1.6.0, decision 8 of plan <c>m8-ext-import-feeds</c>): one
    /// <c>FeedSource</c> as target or, without a target, every source with a follow whose addon is available.
    /// </summary>
    public const string FeedFetch = "feed-fetch";

    /// <summary>
    /// Reads every addon repository and records the newest compatible version per installed addon (ADDONS.md 7.2);
    /// no target, no parameters, a second request returns the queued job.
    /// </summary>
    public const string AddonUpdateCheck = "addon-update-check";

    /// <summary>Deletes everything a removed addon left behind (ADDONS.md 6.2); target = the <c>AddonState</c> row.</summary>
    public const string AddonDeleteData = "addon-delete-data";

    /// <summary>Column length of <see cref="Job.Kind"/>: room for addon kinds <c>&lt;addonId&gt;:&lt;name&gt;</c> (ADDONS.md 3).</summary>
    public const int MaxLength = 200;

    /// <summary>The core kinds. Addon kinds of a host instance come from <see cref="IJobKindCatalog"/>.</summary>
    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Scan, MetadataRefresh, CleanupRun, ImportRun, ImportRematch, RebuildPlayCounts, CleanupImportOrphans, Backup,
        DbMaintenance, TrashPurge, ImportPurge, ItemPurge, LibraryDelete, Housekeeping, StreamDetails, Trickplay,
        ChannelSchedule, EpisodeAirCheck, YouTubeFeeds, AnimeMapping, FeedFetch, AddonUpdateCheck, AddonDeleteData,
    };

    /// <summary>Was <c>POST /jobs</c> annimmt, sonst 400 <c>jobs.kind_not_allowed</c> (DATA_MODEL, D127).</summary>
    public static IReadOnlySet<string> StartableByAdmin { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        RebuildPlayCounts, CleanupImportOrphans, Backup, DbMaintenance, Housekeeping, TrashPurge, StreamDetails,
        Scan, MetadataRefresh, Trickplay,
    };

    /// <summary>Arten aus <see cref="StartableByAdmin"/> mit einer Bibliothek als Ziel: <c>POST /jobs</c> nimmt <c>libraryId</c>, ohne alle (D127).</summary>
    public static IReadOnlySet<string> PerLibrary { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Scan, MetadataRefresh, Trickplay,
    };

    /// <summary>
    /// Je Ziel höchstens ein aktiver Job (<c>Queued</c>, <c>WaitingForApproval</c>, <c>Running</c>), partieller Unique-Index.
    /// Ein zweiter Auftrag bekommt die <c>jobId</c> des vorhandenen.
    /// </summary>
    public static IReadOnlySet<string> OnePerTarget { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        CleanupRun, ItemPurge, LibraryDelete, AddonDeleteData,
    };

    /// <summary>
    /// Arten, von denen der Scheduler höchstens einen Job zugleich ausführt (Re-Review R-H1): weitere warten zurückgestellt,
    /// ohne einen Platz von <c>MaxParallel</c> zu belegen. <c>cleanup-run</c> je Regel teilt sich den globalen Lauf-Lock.
    /// </summary>
    public static IReadOnlySet<string> RunExclusive { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        CleanupRun, FeedFetch, AddonUpdateCheck,
    };

    /// <summary>
    /// Je Ziel höchstens ein <c>Queued</c>-Job, ein weiterer Auftrag wird in ihn zusammengeführt (D62, Review Welle 1 BLK-2).
    /// Ein laufender Job desselben Ziels blockiert nicht: Was während eines Scans ankommt, läuft danach.
    /// </summary>
    public static IReadOnlyDictionary<string, Func<string, string, string>> MergeWhileQueued { get; } =
        new Dictionary<string, Func<string, string, string>>(StringComparer.Ordinal)
        {
            [Scan] = ScanJobParameters.MergeJson,
            [ImportRematch] = Import.ImportRematchJobParameters.MergeJson,
            [MetadataRefresh] = Metadata.MetadataRefreshJobParameters.MergeJson,
            [Trickplay] = Playback.TrickplayJobParameters.MergeJson,
            [ChannelSchedule] = LiveTv.ChannelScheduleJobParameters.MergeJson,
            [FeedFetch] = Feeds.FeedFetchJobParameters.MergeJson,
            [AddonUpdateCheck] = static (_, _) => "{}",
        };
}

/// <summary>
/// Job kinds one host instance runs (ADDONS.md 3): the core kinds of <see cref="JobKinds.All"/> plus the kinds addons
/// registered as <c>&lt;addonId&gt;:&lt;name&gt;</c> with their handlers. Through DI; without addons
/// <see cref="CoreJobKindCatalog"/>.
/// </summary>
public interface IJobKindCatalog
{
    /// <summary>A core kind or an addon kind registered in this host instance.</summary>
    bool IsKnown(string kind);

    /// <summary>The handler of a registered addon kind, <c>null</c> for core and unknown kinds (core handlers come from DI).</summary>
    IJobHandler? AddonHandler(string kind);
}

/// <summary>The catalog of a host without addons: exactly the core kinds.</summary>
public sealed class CoreJobKindCatalog : IJobKindCatalog
{
    public static CoreJobKindCatalog Instance { get; } = new();

    public bool IsKnown(string kind) => kind is not null && JobKinds.All.Contains(kind);

    public IJobHandler? AddonHandler(string kind) => null;
}

/// <summary>Werte für <see cref="Job.TargetType"/>.</summary>
public static class JobTargetTypes
{
    /// <summary>Lauf einer Lösch-Regel (<c>cleanup-run</c>, D106 (1)).</summary>
    public const string CleanupRule = "CleanupRule";

    /// <summary>Lauf ohne Regel (<c>cleanup-run</c> mit <c>Resume</c> bzw. <c>UnmonitorOnly</c>), Ziel-IDs in <see cref="CleanupTriggerTargets"/>.</summary>
    public const string CleanupTrigger = "CleanupTrigger";

    public const string Library = "Library";
    public const string Item = "Item";
    public const string ImportSource = "ImportSource";
    public const string TrashEntry = "TrashEntry";

    /// <summary>A Live TV channel (<c>channel-schedule</c>).</summary>
    public const string Channel = "Channel";

    /// <summary>A feed source row (<c>feed-fetch</c> of one source).</summary>
    public const string FeedSource = "FeedSource";

    /// <summary>An <c>AddonState</c> row (<c>addon-delete-data</c>).</summary>
    public const string Addon = "Addon";
}

/// <summary>
/// Feste Ziel-IDs der <c>cleanup-run</c> ohne Regel (Re-Review R-B1): Jeder Auslöser ist höchstens einmal aktiv, und
/// <c>Resume</c> und <c>UnmonitorOnly</c> verschlucken sich nicht gegenseitig in <see cref="JobKinds.OnePerTarget"/>.
/// </summary>
public static class CleanupTriggerTargets
{
    public static readonly Guid Resume = new("00000000-0000-7000-8000-00000000c1e1");
    public static readonly Guid UnmonitorOnly = new("00000000-0000-7000-8000-00000000c1e2");
}

/// <summary>Auftrag an den Scheduler.</summary>
public sealed record JobRequest(string Kind, string? TargetType = null, Guid? TargetId = null, string Parameters = "{}")
{
    public static JobRequest Create<TParameters>(string kind, string? targetType, Guid? targetId, TParameters parameters) =>
        new(kind, targetType, targetId, JsonSerializer.Serialize(parameters, JobJson.Options));
}

/// <summary>Ergebnis von <see cref="IJobScheduler.EnqueueAsync"/>: <see cref="Created"/> ist <c>false</c>, wenn schon ein aktiver Job desselben Ziels lief.</summary>
public sealed record JobEnqueueResult(Guid JobId, bool Created);

/// <summary>
/// Stellt Jobs ein (D54). Persistiert sofort (<c>Queued</c> übersteht einen Neustart), ausgeführt in der Reihenfolge der
/// Anlage. Wer lange läuft oder Dateien löscht, antwortet mit <c>202 { jobId }</c>.
/// </summary>
public interface IJobScheduler
{
    Task<JobEnqueueResult> EnqueueAsync(JobRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Gibt einen Job in <c>WaitingForApproval</c> frei (M4 <c>approve</c>, Review R-H1): bedingtes Update auf <c>Queued</c>,
    /// mit <paramref name="parameters"/> (JSON) statt der gespeicherten, falls gesetzt, dann in die Warteschlange.
    /// <c>false</c>, wenn der Job nicht (mehr) wartet. Ein <see cref="EnqueueAsync"/> desselben Ziels weckt ihn nicht.
    /// </summary>
    Task<bool> ReleaseWaitingAsync(Guid jobId, string? parameters, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a handler for <paramref name="kind"/> is registered. Callers that enqueue a kind a later plan implements
    /// check this first, so no job ends <c>Failed</c> with <c>jobs.no_handler</c>.
    /// </summary>
    bool CanRun(string kind);
}

/// <summary>
/// Führt eine Job-Art aus, je <see cref="Kind"/> genau ein Handler (DI). Holt seine Locks selbst über
/// <c>IJobLock.AcquireAllAsync</c> mit Schlüsseln aus <see cref="Data.JobLockKeys"/>. Wirft er, endet der Job mit
/// <c>Failed</c> (Meldung aus <see cref="JobFailedException"/> oder generisch), ein Abbruch beim Herunterfahren mit <c>Interrupted</c>.
/// </summary>
public interface IJobHandler
{
    string Kind { get; }

    Task RunAsync(IJobContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Wiederaufnahme beim Start für Module ohne Bezug auf den Host (<c>Data</c>, Fachmodule): wie
/// <c>Server.Jobs.IJobStartupRecovery</c>, das ein Modul nicht implementieren kann (Layering). Der Scheduler ruft beide
/// Arten vor dem Einlesen der <c>Queued</c>-Jobs (Startschritt 15), z. B. <c>library-delete</c> für Bibliotheken mit
/// <c>DeletingAt</c> und unterbrochene <c>metadata-refresh</c> (D53, D54).
/// </summary>
public interface IModuleJobRecovery
{
    Task RecoverAsync(IJobScheduler scheduler, CancellationToken cancellationToken);
}

/// <summary>Was ein laufender Job sieht.</summary>
public interface IJobContext
{
    Guid JobId { get; }

    string? TargetType { get; }

    Guid? TargetId { get; }

    /// <summary>Roh-JSON aus <see cref="Job.Parameters"/>.</summary>
    string Parameters { get; }

    TParameters ReadParameters<TParameters>();

    /// <summary>0 bis 1. Gedrosselt in DB und SSE, der letzte Wert kommt immer an.</summary>
    void ReportProgress(double progress);

    /// <summary>
    /// Zähler des Laufs für <see cref="Job.Result"/> (D65): Schlüssel kebab-case oder <c>&lt;modul&gt;.&lt;zähler&gt;</c>,
    /// höchstens <see cref="JobResults.MaxEntries"/>. Der letzte Aufruf gilt, geschrieben wird mit dem Endzustand
    /// (auch bei <c>Failed</c> und <c>Interrupted</c>). Ins Log schreibt der Handler selbst.
    /// </summary>
    void SetResult(IReadOnlyDictionary<string, long> counters);
}

/// <summary>Grenzen und JSON-Form von <see cref="Job.Result"/> (D65).</summary>
public static class JobResults
{
    public const int MaxEntries = 100;

    public const int MaxKeyLength = 100;

    public static string Write(IReadOnlyDictionary<string, long> counters)
    {
        ArgumentNullException.ThrowIfNull(counters);
        if (counters.Count > MaxEntries)
            throw new ArgumentException($"At most {MaxEntries} counters.", nameof(counters));
        if (counters.Keys.FirstOrDefault(k => string.IsNullOrWhiteSpace(k) || k.Length > MaxKeyLength) is { } bad)
            throw new ArgumentException($"Counter key '{bad}' is empty or longer than {MaxKeyLength}.", nameof(counters));
        return JsonSerializer.Serialize(new SortedDictionary<string, long>(counters.ToDictionary(), StringComparer.Ordinal), JobJson.Options);
    }

    public static IReadOnlyDictionary<string, long>? Read(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<Dictionary<string, long>>(json, JobJson.Options);
}

/// <summary>Fachlicher Abbruch: Job endet mit <c>Failed</c> und <see cref="Code"/> in <see cref="Job.Error"/>.</summary>
public sealed class JobFailedException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}

/// <summary>Einheitliche JSON-Form der <see cref="Job.Parameters"/> (camelCase).</summary>
public static class JobJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// Grenzen für ID-Listen in <see cref="Job.Parameters"/>: Die Spalte fasst 100.000 Zeichen, eine Guid braucht im JSON 39.
/// Unter Postgres scheitert ein längerer Wert, unter SQLite nicht, deshalb kürzen die Verträge selbst.
/// </summary>
public static class JobParameterLimits
{
    public const int MaxIds = 2_000;
}

/// <summary>
/// Parameter von <c>scan</c> (Ziel = Bibliothek). Ohne <see cref="Folders"/> ein Voll-Scan, sonst ein Teil-Scan dieser
/// Pfade (Webhook, <c>DeleteViaArr</c>, Watcher). Pfade sind Snugshelf-Pfade, schon über <c>IPathMapper</c> abgebildet.
/// </summary>
public sealed record ScanJobParameters(IReadOnlyList<string>? Folders = null, string Trigger = ScanTriggers.Manual,
    IReadOnlyList<Guid>? DeletedFileIds = null)
{
    /// <summary>
    /// Zwei Aufträge zu einem: ein Voll-Scan (ohne Ordner) gewinnt samt Auslöser, sonst die Vereinigung der Ordner.
    /// <see cref="DeletedFileIds"/> (von den Lösch-Regeln selbst gelöschte Dateien, D106 (6)) werden immer vereinigt,
    /// auch in einen Voll-Scan.
    /// </summary>
    public static ScanJobParameters Merge(ScanJobParameters queued, ScanJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        var merged = queued.Folders is null ? queued
            : incoming.Folders is null ? incoming
            : queued with { Folders = [.. queued.Folders.Union(incoming.Folders, StringComparer.Ordinal)] };
        var deleted = (queued.DeletedFileIds ?? []).Union(incoming.DeletedFileIds ?? []).ToList();
        return merged with { DeletedFileIds = deleted.Count == 0 ? null : deleted };
    }

    public static string MergeJson(string queued, string incoming) => JsonSerializer.Serialize(
        Merge(Read(queued), Read(incoming)), JobJson.Options);

    private static ScanJobParameters Read(string json) =>
        JsonSerializer.Deserialize<ScanJobParameters>(json, JobJson.Options) ?? new ScanJobParameters();
}

public static class ScanTriggers
{
    public const string Manual = "manual";
    public const string Schedule = "schedule";
    public const string Watcher = "watcher";
    public const string Webhook = "webhook";
    public const string Cleanup = "cleanup";
    public const string CancelDelete = "cancel-delete";
}
