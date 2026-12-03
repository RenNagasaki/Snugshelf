using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>
/// <see cref="IItemVisibilityCache"/>: je User die <see cref="ItemViewer"/>-Sicht im Speicher (eine Instanz, D26), je Item
/// der Eintrag aus <see cref="ItemVisibilityIndex"/> (D66 Punkt 7). Wie der Auth-Cache (D45) merkt sich ein Füllen den
/// Zählerstand vor dem Lesen und schreibt nur, wenn danach nicht verworfen wurde. Abonniert <see cref="ItemsScanned"/>
/// und <see cref="ItemsRemoved"/>, damit der Scanner den Cache nicht kennen muss. <see cref="InvalidateAll"/> leert beide Teile.
/// The non-admin view of a DB admin (<c>allowAdmin: false</c>, D138) is cached apart; both invalidations clear it too.
/// </summary>
public sealed class ItemVisibilityCache : IItemVisibilityCache, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly ItemVisibilityIndex _items;
    private readonly ConcurrentDictionary<Guid, ItemViewer> _viewers = new();
    private readonly ConcurrentDictionary<Guid, ItemViewer> _restrictedViewers = new();
    private readonly ConcurrentDictionary<Guid, long> _counters = new();
    private readonly Lock _sync = new();
    private readonly IDisposable[] _subscriptions;
    private long _epoch;

    public ItemVisibilityCache(IServiceProvider services, IEventBus events, ItemVisibilityIndex items)
    {
        ArgumentNullException.ThrowIfNull(events);
        _services = services;
        _items = items;
        _subscriptions =
        [
            events.Subscribe<ItemsScanned>(e => InvalidateItems(e.ItemIds)),
            events.Subscribe<ItemsRemoved>(e => InvalidateItems(e.ItemIds)),
        ];
    }

    public ValueTask<ItemViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken) =>
        GetViewerAsync(userId, allowAdmin: true, cancellationToken);

    public async ValueTask<ItemViewer?> GetViewerAsync(Guid userId, bool allowAdmin, CancellationToken cancellationToken)
    {
        var viewers = allowAdmin ? _viewers : _restrictedViewers;
        if (viewers.TryGetValue(userId, out var cached))
            return cached;
        if (!allowAdmin && _viewers.TryGetValue(userId, out var full) && !full.IsAdmin)
            return full;
        var before = Snapshot(userId);
        await using var db = await Contexts().CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var viewer = await LoadAsync(db, userId, allowAdmin, cancellationToken).ConfigureAwait(false);
        return Store(viewers, userId, before, viewer);
    }

    public ItemViewer? GetViewer(Guid userId)
    {
        if (_viewers.TryGetValue(userId, out var cached))
            return cached;
        var before = Snapshot(userId);
        using var db = Contexts().CreateDbContext();
        var viewer = LoadAsync(db, userId, allowAdmin: true, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return Store(_viewers, userId, before, viewer);
    }

    public async ValueTask<bool> CanSeeItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        var viewer = await GetViewerAsync(userId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return false;
        var entry = await _items.GetAsync(itemId, cancellationToken).ConfigureAwait(false);
        return entry.VisibleTo(viewer);
    }

    public void InvalidateUser(Guid userId)
    {
        lock (_sync)
        {
            _counters.AddOrUpdate(userId, 1, (_, c) => c + 1);
            _viewers.TryRemove(userId, out _);
            _restrictedViewers.TryRemove(userId, out _);
        }
    }

    public void InvalidateItems(IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        _items.Invalidate(itemIds);
    }

    public void InvalidateAll()
    {
        lock (_sync)
        {
            _epoch++;
            _viewers.Clear();
            _restrictedViewers.Clear();
        }
        _items.Clear();
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
    }

    internal int Count => _viewers.Count;

    private ItemViewer? Store(ConcurrentDictionary<Guid, ItemViewer> viewers, Guid userId, (long Counter, long Epoch) before, ItemViewer? viewer)
    {
        lock (_sync)
        {
            if (viewer is not null && Snapshot(userId) == before)
                viewers[userId] = viewer;
        }
        return viewer;
    }

    private (long Counter, long Epoch) Snapshot(Guid userId) =>
        (_counters.TryGetValue(userId, out var counter) ? counter : 0, Interlocked.Read(ref _epoch));

    private IDbContextFactory<SnugshelfDbContext> Contexts() => ItemVisibilityIndex.Contexts(_services);

    private static async ValueTask<ItemViewer?> LoadAsync(SnugshelfDbContext db, Guid userId, bool allowAdmin, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem)
            .Select(u => new { u.Role, u.MaxAge, u.UnratedPolicy }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null)
            return null;
        if (user.Role == UserRole.Admin)
        {
            if (allowAdmin)
                return ItemViewer.Admin(userId);
            var all = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Select(l => l.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return new ItemViewer(userId, false, all.ToHashSet(), user.MaxAge, user.UnratedPolicy);
        }
        var libraries = await db.UserLibraryAccess.AsNoTracking().Where(a => a.UserId == userId).Select(a => a.LibraryId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ItemViewer(userId, false, libraries.ToHashSet(), user.MaxAge, user.UnratedPolicy);
    }
}

/// <summary>Sicht-Eintrag eines Items, unabhängig vom User. <see cref="Hidden"/>: entfernt, Bibliothek im Löschen oder unbekannt.</summary>
public readonly record struct ItemVisibilityEntry(Guid LibraryId, int? EffectiveAgeRating, bool Hidden)
{
    public static ItemVisibilityEntry HiddenItem { get; } = new(Guid.Empty, null, true);

    /// <summary>Sicht = <see cref="ItemViewer.CanSee"/> und nicht <see cref="Hidden"/> (D66 Punkt 7), auch für Admins.</summary>
    public bool VisibleTo(ItemViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return !Hidden && viewer.CanSee(LibraryId, EffectiveAgeRating);
    }
}

/// <summary>
/// Item-Teil des Sichtbarkeits-Caches (D66 Punkt 7): <c>itemId → (LibraryId, EffectiveAgeRating, Hidden)</c>, je Item ein
/// Eintrag, nicht je User × Item. Gelesen wird über <c>db.VisibleItemsFor(ItemViewer.Admin(…))</c>: Admins sehen keine
/// entfernten Items und keine Bibliotheken im Löschen, „nicht gefunden“ ist also <see cref="ItemVisibilityEntry.Hidden"/>.
/// Gefragt wird nur nach IDs, die es gab (Bild → Item, Events), also bleibt die Menge durch die Items begrenzt. Verworfen
/// wird nach dem Commit (<see cref="IItemVisibilityCache.InvalidateItems"/>), ein Füllen schreibt nur, wenn seit dem
/// Lesen nichts verworfen wurde (Zähler wie D45). Speicher je Eintrag: siehe <c>src/Snugshelf.Metadata/CLAUDE.md</c> › Altersfreigabe.
/// </summary>
public sealed class ItemVisibilityIndex(IServiceProvider services)
{
    private const int Chunk = 500;
    private readonly ConcurrentDictionary<Guid, ItemVisibilityEntry> _entries = new();
    private readonly Lock _sync = new();
    private long _generation;

    public async ValueTask<ItemVisibilityEntry> GetAsync(Guid itemId, CancellationToken cancellationToken)
    {
        if (_entries.TryGetValue(itemId, out var cached))
            return cached;
        var loaded = await LoadAsync([itemId], cancellationToken).ConfigureAwait(false);
        return loaded[itemId];
    }

    /// <summary>Einträge zu allen IDs, Fehltreffer in einer Abfrage je 500 IDs.</summary>
    public async ValueTask<IReadOnlyDictionary<Guid, ItemVisibilityEntry>> GetManyAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new Dictionary<Guid, ItemVisibilityEntry>();
        var missing = new List<Guid>();
        foreach (var id in itemIds.Distinct())
        {
            if (_entries.TryGetValue(id, out var cached))
                result[id] = cached;
            else
                missing.Add(id);
        }
        if (missing.Count > 0)
        {
            foreach (var (id, entry) in await LoadAsync(missing, cancellationToken).ConfigureAwait(false))
                result[id] = entry;
        }
        return result;
    }

    public void Invalidate(IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        lock (_sync)
        {
            _generation++;
            foreach (var id in itemIds)
                _entries.TryRemove(id, out _);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _generation++;
            _entries.Clear();
        }
    }

    internal int Count => _entries.Count;

    private async Task<Dictionary<Guid, ItemVisibilityEntry>> LoadAsync(List<Guid> itemIds, CancellationToken cancellationToken)
    {
        var before = Interlocked.Read(ref _generation);
        var result = itemIds.ToDictionary(id => id, _ => ItemVisibilityEntry.HiddenItem);
        await using (var db = await Contexts(services).CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var visible = db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty));
            foreach (var chunk in itemIds.Chunk(Chunk))
            {
                var rows = await visible.Where(i => chunk.Contains(i.Id)).Select(i => new { i.Id, i.LibraryId, i.EffectiveAgeRating })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var row in rows)
                    result[row.Id] = new ItemVisibilityEntry(row.LibraryId, row.EffectiveAgeRating, Hidden: false);
            }
        }
        lock (_sync)
        {
            if (Interlocked.Read(ref _generation) == before)
            {
                foreach (var (id, entry) in result)
                    _entries[id] = entry;
            }
        }
        return result;
    }

    // DB erst beim Aufruf auflösen: Der OpenAPI-Export baut die Dienste ohne gültige Einstellungen.
    internal static IDbContextFactory<SnugshelfDbContext> Contexts(IServiceProvider services) =>
        (IDbContextFactory<SnugshelfDbContext>)(services.GetService(typeof(IDbContextFactory<SnugshelfDbContext>))
            ?? throw new InvalidOperationException("IDbContextFactory<SnugshelfDbContext> is not registered."));
}
