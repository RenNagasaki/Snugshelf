using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;

namespace Snugshelf.Server.Views.Catalogue;

/// <summary>
/// Registered catalogues in <c>ClientCatalogue</c> (VIEWS.md 6.2) with a bounded cache of parsed catalogues by hash.
/// <c>LastUsedAt</c> is written at most once per UTC day per hash: the cache remembers the day of the last write, and the
/// write itself is conditional on an older value, so a restart does not write twice. A lookup whose row is gone
/// (housekeeping, restore) evicts the hash and answers unknown.
/// </summary>
public sealed class ClientCatalogueStore(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public const int CacheCapacity = 256;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<CacheEntry> _recent = new();

    /// <summary>Stores an accepted catalogue; true when it is new (201), false when the hash was known (200).</summary>
    public async Task<bool> RegisterAsync(ClientCatalogueReadResult.Accepted catalogue, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        var now = Now();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await TouchAsync(db, catalogue.Hash, now, cancellationToken).ConfigureAwait(false))
        {
            Remember(catalogue.Hash, catalogue.Catalogue, now);
            return false;
        }
        db.ClientCatalogues.Add(new ClientCatalogue { Hash = catalogue.Hash, Document = catalogue.Json, CreatedAt = now, LastUsedAt = now });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!await check.ClientCatalogues.AnyAsync(c => c.Hash == catalogue.Hash, cancellationToken).ConfigureAwait(false))
                throw;
            Remember(catalogue.Hash, catalogue.Catalogue, now);
            return false;
        }
        Remember(catalogue.Hash, catalogue.Catalogue, now);
        return true;
    }

    /// <summary>The parsed catalogue of <paramref name="hash"/>, null when unknown. Marks it used (once a day).</summary>
    public async Task<ClientCatalogueDocument?> FindAsync(string hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hash);
        var now = Now();
        var today = Day(now);
        var cached = Cached(hash);
        if (cached is { } fresh && fresh.Day == today)
            return fresh.Catalogue;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var exists = await TouchAsync(db, hash, now, cancellationToken).ConfigureAwait(false);
        var catalogue = exists ? cached?.Catalogue : null;
        if (exists && catalogue is null)
        {
            var json = await db.ClientCatalogues.AsNoTracking().Where(c => c.Hash == hash).Select(c => c.Document)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            catalogue = json is null ? null : ClientCatalogueNormalizer.FromJson(json);
        }
        if (catalogue is null)
        {
            Evict([hash]);
            return null;
        }
        Remember(hash, catalogue, now);
        return catalogue;
    }

    public void Evict(IEnumerable<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        lock (_lock)
        {
            foreach (var hash in hashes)
            {
                if (_entries.Remove(hash, out var node))
                    _recent.Remove(node);
            }
        }
    }

    /// <summary>Sets <c>LastUsedAt</c> when it lies before today (UTC); true when the row exists.</summary>
    private static async Task<bool> TouchAsync(SnugshelfDbContext db, string hash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var dayStart = new DateTimeOffset(Day(now).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var updated = await db.ClientCatalogues.Where(c => c.Hash == hash && c.LastUsedAt < dayStart)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, now), cancellationToken).ConfigureAwait(false);
        return updated > 0 || await db.ClientCatalogues.AnyAsync(c => c.Hash == hash, cancellationToken).ConfigureAwait(false);
    }

    private CacheEntry? Cached(string hash)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(hash, out var node))
                return null;
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value;
        }
    }

    private void Remember(string hash, ClientCatalogueDocument catalogue, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_entries.Remove(hash, out var old))
                _recent.Remove(old);
            _entries[hash] = _recent.AddFirst(new CacheEntry(hash, catalogue, Day(now)));
            while (_entries.Count > CacheCapacity && _recent.Last is { } last)
            {
                _recent.RemoveLast();
                _entries.Remove(last.Value.Hash);
            }
        }
    }

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);

    private sealed record CacheEntry(string Hash, ClientCatalogueDocument Catalogue, DateOnly Day);
}
