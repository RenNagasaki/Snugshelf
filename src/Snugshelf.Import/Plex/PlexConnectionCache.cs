using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Plex;

/// <summary>
/// Speicher des Plex-Handlers je Verbindung (Singleton, mehrere Quellen zugleich): Server-Tokens der Accounts aus
/// <c>shared_servers</c> und die Abbildung <c>ratingKey</c> → <c>SourceItemKey</c> je Bibliothek. Schlüssel = URL +
/// SHA-256 des Owner-Tokens, Ablauf 1 h (Re-Review R-N4): Jeder <c>GetAccountsAsync</c> erneuert die Tokens, die Tokens
/// archivierter Quellen verfallen so von selbst. Nur im Speicher, nie in <c>SourceAccount</c>, nie im Log.
/// </summary>
public sealed class PlexConnectionCache(TimeProvider clock)
{
    /// <summary>Lebensdauer eines Eintrags.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, Entry<IReadOnlyDictionary<string, string>>> _tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Connection, string Library), Entry<IReadOnlyDictionary<string, string>>> _indexes = new();

    /// <summary>Schlüssel einer Verbindung (URL + Hash des Owner-Tokens, nie das Token selbst).</summary>
    public static string KeyOf(SourceConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connection.Token ?? string.Empty)));
        return connection.Url.AbsoluteUri.TrimEnd('/') + "|" + hash;
    }

    /// <summary>Server-Tokens je Account-Schlüssel (ohne Owner), <c>null</c> = keine oder abgelaufen.</summary>
    public IReadOnlyDictionary<string, string>? AccountTokens(SourceConnection connection) =>
        Fresh(_tokens, KeyOf(connection));

    public void SetAccountTokens(SourceConnection connection, IReadOnlyDictionary<string, string> tokens)
    {
        Prune();
        _tokens[KeyOf(connection)] = new(clock.GetUtcNow() + Lifetime, tokens);
    }

    public void ClearAccountTokens(SourceConnection connection) => _tokens.TryRemove(KeyOf(connection), out _);

    /// <summary><c>ratingKey</c> → <c>SourceItemKey</c> einer Bibliothek, <c>null</c> = nicht geladen oder abgelaufen.</summary>
    public IReadOnlyDictionary<string, string>? Index(SourceConnection connection, string libraryKey) =>
        Fresh(_indexes, (KeyOf(connection), libraryKey));

    public void SetIndex(SourceConnection connection, string libraryKey, IReadOnlyDictionary<string, string> index)
    {
        Prune();
        _indexes[(KeyOf(connection), libraryKey)] = new(clock.GetUtcNow() + Lifetime, index);
    }

    private IReadOnlyDictionary<string, string>? Fresh<TKey>(ConcurrentDictionary<TKey, Entry<IReadOnlyDictionary<string, string>>> store, TKey key)
        where TKey : notnull
    {
        if (!store.TryGetValue(key, out var entry))
            return null;
        if (entry.Expires > clock.GetUtcNow())
            return entry.Value;
        store.TryRemove(KeyValuePair.Create(key, entry));
        return null;
    }

    private void Prune()
    {
        var now = clock.GetUtcNow();
        foreach (var pair in _tokens.Where(p => p.Value.Expires <= now))
            _tokens.TryRemove(pair);
        foreach (var pair in _indexes.Where(p => p.Value.Expires <= now))
            _indexes.TryRemove(pair);
    }

    private sealed record Entry<T>(DateTimeOffset Expires, T Value);
}
