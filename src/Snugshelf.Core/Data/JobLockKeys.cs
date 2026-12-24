using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Data;

/// <summary>
/// Lock-Katalog (M1, GAP-3/T-2, D60): alle Schlüssel für <see cref="IJobLock"/> und ihre globale Reihenfolge. Wer mehrere
/// Locks hält, holt sie in aufsteigendem Rang, gleiche Ränge aufsteigend nach Schlüssel (ordinal, die IDs in Kleinbuchstaben
/// mit Bindestrichen, also nach der Textform der GUID). Mehrere Locks deshalb nur über
/// <see cref="JobLockExtensions.AcquireAllAsync"/>, das selbst sortiert. <c>InProcessJobLock</c> lehnt Schlüssel ab,
/// die nicht im Katalog stehen.
/// Ein neuer Schlüssel braucht hier einen Rang und eine Zeile in ARCHITECTURE §9 „Lock-Katalog“.
/// </summary>
public static class JobLockKeys
{
    /// <summary>Rang 10: läuft <c>backup</c>. Geplante <c>cleanup-run</c>/<c>import-run</c> holen und lösen ihn nur, um zu warten (D57).</summary>
    public const string Backup = "backup";

    /// <summary>Rang 30: der Lauf-Lock der Lösch-Regeln.</summary>
    public const string CleanupRun = "cleanup-run";

    /// <summary>Rang 40: höchstens ein <c>import-rematch</c> zugleich (IMPORT „Ablauf“), vor den Quellen.</summary>
    public const string ImportRematch = "import-rematch";

    /// <summary>Rang 60: Papierkorb (<c>trash-purge</c>, Restore, Löschen von <c>TrashEntry</c>-Zeilen).</summary>
    public const string Trash = "trash";

    /// <summary>Rang 70: Schlüsseldateien in <c>/config/keys</c> (T8).</summary>
    public const string Keys = "keys";

    /// <summary>Rang 80: alles, was die Menge der Admins ändert (D38).</summary>
    public const string AdminSet = "admin-set";

    /// <summary>Prefix of <see cref="AddonInstall"/>.</summary>
    public const string AddonInstallPrefix = "addon-install:";

    /// <summary>
    /// Rank 15: install, update, confirm, removal and data deletion of one addon (ADDONS.md 7). The installer takes it
    /// after <see cref="Backup"/>, because both change <c>/config/addons</c>.
    /// </summary>
    public static string AddonInstall(string addonId)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        return AddonInstallPrefix + addonId;
    }

    private const string ScanPrefix = "scan:";
    private const string ChannelPrefix = "channel:";
    private const string ImportSourcePrefix = "import-source:";

    /// <summary>Rang 20: Scan einer Bibliothek, auch von <c>metadata-refresh</c>, <c>item-purge</c> und <c>library-delete</c> gehalten.</summary>
    public static string Scan(Guid libraryId) => ScanPrefix + libraryId.ToString("D");

    /// <summary>Rank 25: one Live TV channel (<c>channel-schedule</c>, channel edits, purge and merge participants for affected channels).</summary>
    public static string Channel(Guid channelId) => ChannelPrefix + channelId.ToString("D");

    /// <summary>Rang 50: eine Import-Quelle (Lauf, Neuabgleich, <c>IHistorySync</c>, <c>import-purge</c>).</summary>
    public static string ImportSource(Guid importSourceId) => ImportSourcePrefix + importSourceId.ToString("D");

    private const string MediaRequestUserPrefix = "media-request-user:";
    private const string RequestTitlePrefix = "request-title:";
    private const string RequestSendPrefix = "request-send:";

    /// <summary>Rank 32: quota check and insert of one user's requests (D146).</summary>
    public static string MediaRequestUser(Guid userId) => MediaRequestUserPrefix + userId.ToString("D");

    /// <summary>
    /// Rank 33: one requested title across every service (duplicate check and insert, D146 (4)). Kind is <c>movie</c> or
    /// <c>show</c>.
    /// </summary>
    public static string RequestTitle(DiscoverKind kind, CatalogueId catalogueId) =>
        RequestTitlePrefix + KindSegment(kind) + ":" + CatalogueKey(catalogueId);

    /// <summary>Rank 34: sending one title to one service (send, retry, cancel; D146).</summary>
    public static string RequestSend(Guid serviceId, CatalogueId catalogueId) =>
        RequestSendPrefix + serviceId.ToString("D") + ":" + CatalogueKey(catalogueId);

    private static string KindSegment(DiscoverKind kind) => kind switch
    {
        DiscoverKind.Movie => "movie",
        DiscoverKind.Show => "show",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static string CatalogueKey(CatalogueId catalogueId) =>
        catalogueId.Provider is null ? throw new ArgumentException("The default catalogue id has no value.", nameof(catalogueId)) : catalogueId.ToString();

    private const string YouTubeAccountPrefix = "youtube-account:";

    /// <summary>Rank 36: one user's YouTube account link (link, relink, unlink and the ticker run of that user; D164).</summary>
    public static string YouTubeAccount(Guid userId) => YouTubeAccountPrefix + userId.ToString("D");

    private const string AddonPrefix = "addon:";

    /// <summary>Lowest rank of the addon band (ADDONS.md 3), above every core rank.</summary>
    public const int AddonRankMin = 100;

    /// <summary>Highest rank of the addon band.</summary>
    public const int AddonRankMax = 199;

    /// <summary>
    /// Key of an addon lock: <c>addon:&lt;rank&gt;:&lt;addonId&gt;:&lt;name&gt;[:&lt;suffix&gt;]</c>. The rank travels in the
    /// key, so <see cref="Rank"/> needs no registry; <c>InProcessJobLock</c> checks name and rank against
    /// <see cref="IAddonLockCatalog"/>.
    /// </summary>
    public static string Addon(int rank, string addonId, string name, string? suffix = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, AddonRankMin);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rank, AddonRankMax);
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (addonId.Contains(':', StringComparison.Ordinal) || name.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException("Addon id and lock name must not contain ':'.", nameof(name));
        var key = AddonPrefix + rank.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + addonId + ":" + name;
        return suffix is null ? key : key + ":" + suffix;
    }

    /// <summary>
    /// Reads an addon key built by <see cref="Addon"/>. <c>false</c> for a key without the <c>addon:</c> prefix; a key
    /// with the prefix but without rank, id or name, or with a rank outside 100..199, is a programming error.
    /// </summary>
    public static bool TryParseAddon(string key, out int rank, out string addonId, out string name)
    {
        ArgumentNullException.ThrowIfNull(key);
        rank = 0;
        addonId = name = string.Empty;
        if (!key.StartsWith(AddonPrefix, StringComparison.Ordinal))
            return false;
        var parts = key.Split(':', 5);
        if (parts.Length < 4 || parts[2].Length == 0 || parts[3].Length == 0
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out rank)
            || rank < AddonRankMin || rank > AddonRankMax)
            throw new ArgumentException($"Addon lock key '{key}' is not 'addon:<rank 100..199>:<addonId>:<name>[:<suffix>]'.", nameof(key));
        addonId = parts[2];
        name = parts[3];
        return true;
    }

    /// <summary>Rang eines Schlüssels. Unbekannte Schlüssel sind ein Programmierfehler.</summary>
    public static int Rank(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (TryParseAddon(key, out var addonRank, out _, out _))
            return addonRank;
        return key switch
        {
            Backup => 10,
            CleanupRun => 30,
            ImportRematch => 40,
            Trash => 60,
            Keys => 70,
            AdminSet => 80,
            _ when key.StartsWith(AddonInstallPrefix, StringComparison.Ordinal) => 15,
            _ when key.StartsWith(ScanPrefix, StringComparison.Ordinal) => 20,
            _ when key.StartsWith(ChannelPrefix, StringComparison.Ordinal) => 25,
            _ when key.StartsWith(MediaRequestUserPrefix, StringComparison.Ordinal) => 32,
            _ when key.StartsWith(RequestTitlePrefix, StringComparison.Ordinal) => 33,
            _ when key.StartsWith(RequestSendPrefix, StringComparison.Ordinal) => 34,
            _ when key.StartsWith(YouTubeAccountPrefix, StringComparison.Ordinal) => 36,
            _ when key.StartsWith(ImportSourcePrefix, StringComparison.Ordinal) => 50,
            _ => throw new ArgumentException($"Lock key '{key}' is not in the lock catalog (JobLockKeys).", nameof(key)),
        };
    }

    /// <summary>Vergleicht in globaler Reihenfolge: Rang, dann Schlüssel ordinal.</summary>
    public static int Compare(string a, string b)
    {
        var byRank = Rank(a).CompareTo(Rank(b));
        return byRank != 0 ? byRank : string.CompareOrdinal(a, b);
    }
}

/// <summary>
/// Lock names and ranks addons registered in this host instance (ADDONS.md 3). <c>InProcessJobLock</c> refuses an
/// <c>addon:</c> key whose name and rank are not registered. Without addons <see cref="EmptyAddonLockCatalog"/>.
/// </summary>
public interface IAddonLockCatalog
{
    bool IsRegistered(string addonId, string name, int rank);
}

/// <summary>The catalog of a host without addons: no addon lock is registered.</summary>
public sealed class EmptyAddonLockCatalog : IAddonLockCatalog
{
    public static EmptyAddonLockCatalog Instance { get; } = new();

    public bool IsRegistered(string addonId, string name, int rank) => false;
}

public static class JobLockExtensions
{
    /// <summary>
    /// Holt alle Schlüssel in globaler Reihenfolge (Duplikate einmal) und wartet auf jeden. Dispose gibt sie in
    /// umgekehrter Reihenfolge frei. Bricht das Warten ab, sind die schon geholten wieder frei.
    /// </summary>
    public static async Task<IAsyncDisposable> AcquireAllAsync(this IJobLock locks, IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(locks);
        ArgumentNullException.ThrowIfNull(keys);
        var ordered = keys.Distinct(StringComparer.Ordinal).ToList();
        ordered.Sort(JobLockKeys.Compare);
        var held = new List<IAsyncDisposable>(ordered.Count);
        try
        {
            foreach (var key in ordered)
                held.Add(await locks.AcquireAsync(key, cancellationToken).ConfigureAwait(false));
        }
        catch
        {
            await ReleaseAsync(held).ConfigureAwait(false);
            throw;
        }
        return new Held(held);
    }

    private static async ValueTask ReleaseAsync(List<IAsyncDisposable> held)
    {
        for (var i = held.Count - 1; i >= 0; i--)
            await held[i].DisposeAsync().ConfigureAwait(false);
        held.Clear();
    }

    private sealed class Held(List<IAsyncDisposable> held) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ReleaseAsync(held);
    }
}
