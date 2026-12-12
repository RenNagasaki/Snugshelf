using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Matching;

namespace Snugshelf.Import.Runs;

/// <summary>
/// Parameter von <c>import-run</c> (Ziel = <c>ImportSource</c>). Der Lauf legt seinen <c>ImportRun</c> beim Start an.
/// <see cref="Watchlist"/>: also import the watchlists of the mapped accounts (D155 (h), default on).
/// <see cref="Self"/> set = a user's self-import (no <c>ImportRun</c>, target the source or none for the watchlist only).
/// </summary>
public sealed record ImportRunJobParameters(
    bool DryRun = true,
    ImportRunTrigger Trigger = ImportRunTrigger.Manual,
    bool Watchlist = true,
    SelfImport.SelfImportJobParameters? Self = null);

/// <summary>Zeiten des Laufs und des Abgleichs, Tests setzen kürzere per DI (die letzte Registrierung gewinnt).</summary>
public sealed class ImportRunOptions
{
    /// <summary>Abstand der Prüfung auf abgeschlossene Scans (ohne Lock, IMPORT „Ablauf“ 3).</summary>
    public TimeSpan ScanPollInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>So lange wartet <c>IHistorySync</c> auf den Lock der Quelle, danach <c>Busy</c> (DELETION_RULES „Parallelbetrieb“).</summary>
    public TimeSpan SyncLockWait { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Quell-Items je Transaktion beim Schreiben.</summary>
    public int BatchSize { get; init; } = 200;

    /// <summary>Takt des Zeitplans (<c>ImportScheduleService</c>).</summary>
    public TimeSpan ScheduleInterval { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Was mit einem Quell-Item passiert (Ergebnis des Matchings im Lauf oder der gespeicherte Stand im Abgleich).
/// <see cref="Part"/>: Teil einer Doppelfolge nach D97 (<c>Matched</c>, Offset 0, Plays geparkt).
/// <see cref="Snapshot"/> gesetzt = Abbild aus der Bibliotheksabfrage dieses Laufs schreiben (sonst bleibt das gespeicherte).
/// <see cref="MatchedBy"/> gesetzt = manuelle Zuordnung setzen (<c>Manual</c>, D49) oder lösen (<c>Auto</c>, Neuabgleich
/// nach <c>DELETE …/match</c>), dann gilt das Ergebnis auch für ein <c>Manual</c>-Quell-Item. Ohne bleibt ein
/// <c>Manual</c>-Quell-Item unverändert.
/// </summary>
public sealed record SourceItemPlan(
    string SourceItemKey,
    ImportMatchStatus Status,
    Guid? ItemId,
    bool Part,
    SourceItem? Item = null,
    SourceSnapshot? Snapshot = null,
    string? IdentityHash = null,
    ImportMatchedBy? MatchedBy = null)
{
    /// <summary>Item, an das Plays und Zustand gehen: nur das Haupt-Quell-Item eines Treffers, sonst geparkt.</summary>
    public Guid? Target => Status == ImportMatchStatus.Matched && !Part ? ItemId : null;
}

/// <summary>Zustand eines zugeordneten Accounts zu einem Quell-Item.</summary>
public sealed record UserStatePlan(Guid UserId, string AccountKey, ImportedState State);

/// <summary>Ein Quell-Item mit den Zuständen aller gelesenen Accounts.</summary>
public sealed record SourceItemWork(SourceItemPlan Plan, IReadOnlyList<UserStatePlan> States);

/// <summary>Zähler je User für <see cref="ImportRunUserReport"/>.</summary>
public sealed class UserCounters
{
    public long Imported { get; set; }

    public long Unchanged { get; set; }

    public long Unmatched { get; set; }

    public long Conflicts { get; set; }

    public long Plays { get; set; }

    public long ParkedPlays { get; set; }
}

/// <summary>Ergebnis eines Batches.</summary>
public sealed class WriteOutcome
{
    public Dictionary<Guid, UserCounters> Users { get; } = [];

    /// <summary>Items, deren Benutzerstatus sich für den User geändert haben kann (Event <c>item-state</c>).</summary>
    public Dictionary<Guid, HashSet<Guid>> StateItems { get; } = [];

    public HashSet<Guid> AffectedItems { get; } = [];

    public bool SourceResetSuspected { get; set; }

    public List<(Guid UserId, string SourceKey)> NewPlayKeys { get; } = [];

    public UserCounters For(Guid userId)
    {
        if (!Users.TryGetValue(userId, out var counters))
            Users[userId] = counters = new UserCounters();
        return counters;
    }

    public void AddState(Guid userId, Guid itemId)
    {
        if (!StateItems.TryGetValue(userId, out var items))
            StateItems[userId] = items = [];
        items.Add(itemId);
    }

    public void MergeInto(WriteOutcome total)
    {
        ArgumentNullException.ThrowIfNull(total);
        foreach (var (user, c) in Users)
        {
            var t = total.For(user);
            t.Imported += c.Imported;
            t.Unchanged += c.Unchanged;
            t.Unmatched += c.Unmatched;
            t.Conflicts += c.Conflicts;
            t.Plays += c.Plays;
            t.ParkedPlays += c.ParkedPlays;
        }
        foreach (var (user, items) in StateItems)
        {
            foreach (var item in items)
                total.AddState(user, item);
        }
        total.AffectedItems.UnionWith(AffectedItems);
        total.SourceResetSuspected |= SourceResetSuspected;
        total.NewPlayKeys.AddRange(NewPlayKeys);
    }
}

/// <summary>
/// Bekannte <c>SourceKey</c>s einer Quelle je User für „Quelle zurückgesetzt?“ (D90): Ein neuer Schlüssel, dessen Teil vor dem
/// letzten <c>:</c> (die Historie-ID) schon mit anderem Zeitpunkt bekannt ist, deutet auf einen Restore der Quelle.
/// </summary>
public sealed class KnownPlayKeys
{
    private readonly HashSet<(Guid UserId, string Key)> _keys = [];
    private readonly HashSet<(Guid UserId, string Prefix)> _prefixes = [];

    public void Add(Guid userId, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_keys.Add((userId, key)) && Prefix(key) is { } prefix)
            _prefixes.Add((userId, prefix));
    }

    public bool Contains(Guid userId, string key) => _keys.Contains((userId, key));

    /// <summary>
    /// Unbekannter Schlüssel mit bekannter Historie-ID. Ohne Historie-ID baut der Handler <c>{SourceItemKey}:{playedAt}</c>
    /// (D90), dann ist der Teil davor das Quell-Item und ein weiterer Zeitpunkt nur eine weitere Wiedergabe.
    /// </summary>
    public bool IsReset(Guid userId, string key, string sourceItemKey) =>
        !_keys.Contains((userId, key)) && Prefix(key) is { } prefix && prefix != sourceItemKey && _prefixes.Contains((userId, prefix));

    private static string? Prefix(string key)
    {
        var colon = key.LastIndexOf(':');
        return colon > 0 ? key[..colon] : null;
    }
}
