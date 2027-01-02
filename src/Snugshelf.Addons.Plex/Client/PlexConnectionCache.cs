using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// What is kept per connection, for several sources at once: the server tokens of the accounts from <c>shared_servers</c> and the
/// map <c>ratingKey</c> to item key per library. Keyed by URL and SHA-256 of the owner token, kept for <see cref="Lifetime"/>, so
/// the tokens of an archived source expire on their own. Only in memory, never in an account and never in a log.
/// </summary>
internal sealed class PlexConnectionCache(AddonContext context)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, Entry> _tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Connection, string Library), Entry> _indexes = new();

    /// <summary>The key of a connection: URL and hash of the owner token, never the token itself.</summary>
    public static string KeyOf(ImportConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connection.Token ?? string.Empty)));
        return connection.Url.AbsoluteUri.TrimEnd('/') + "|" + hash;
    }

    /// <summary>The server tokens per account key without the owner, <c>null</c> when there are none or they expired.</summary>
    public IReadOnlyDictionary<string, string>? AccountTokens(ImportConnection connection) => Fresh(_tokens, KeyOf(connection));

    public void SetAccountTokens(ImportConnection connection, IReadOnlyDictionary<string, string> tokens)
    {
        Prune();
        _tokens[KeyOf(connection)] = NewEntry(tokens);
    }

    public void ClearAccountTokens(ImportConnection connection) => _tokens.TryRemove(KeyOf(connection), out _);

    /// <summary><c>ratingKey</c> to item key of a library, <c>null</c> when it was not loaded or expired.</summary>
    public IReadOnlyDictionary<string, string>? Index(ImportConnection connection, string libraryKey) =>
        Fresh(_indexes, (KeyOf(connection), libraryKey));

    public void SetIndex(ImportConnection connection, string libraryKey, IReadOnlyDictionary<string, string> index)
    {
        Prune();
        _indexes[(KeyOf(connection), libraryKey)] = NewEntry(index);
    }

    private Entry NewEntry(IReadOnlyDictionary<string, string> value) => new(context.TimeProvider.GetUtcNow() + Lifetime, value);

    private IReadOnlyDictionary<string, string>? Fresh<TKey>(ConcurrentDictionary<TKey, Entry> store, TKey key)
        where TKey : notnull
    {
        if (!store.TryGetValue(key, out var entry))
            return null;
        if (entry.Expires > context.TimeProvider.GetUtcNow())
            return entry.Value;
        store.TryRemove(KeyValuePair.Create(key, entry));
        return null;
    }

    private void Prune()
    {
        var now = context.TimeProvider.GetUtcNow();
        foreach (var pair in _tokens.Where(p => p.Value.Expires <= now))
            _tokens.TryRemove(pair);
        foreach (var pair in _indexes.Where(p => p.Value.Expires <= now))
            _indexes.TryRemove(pair);
    }

    private sealed record Entry(DateTimeOffset Expires, IReadOnlyDictionary<string, string> Value);
}
