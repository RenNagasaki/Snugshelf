using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>
/// <see cref="IItemVisibilityCache"/>: je User die <see cref="ItemViewer"/>-Sicht im Speicher (eine Instanz, D26). Wie der
/// Auth-Cache (D45) merkt sich ein Füllen den Zählerstand vor dem Lesen und schreibt nur, wenn danach nicht verworfen
/// wurde. Bis Plan <c>m1-age</c> hält der Cache keine Item-Einträge: <see cref="CanSeeItemAsync"/> fragt die DB über
/// <see cref="VisibleItems.VisibleItemsFor"/>, <see cref="InvalidateItems"/> hat nichts zu verwerfen. Abonniert
/// <see cref="ItemsScanned"/> und <see cref="ItemsRemoved"/>, damit der Scanner den Cache nicht kennen muss.
/// </summary>
public sealed class ItemVisibilityCache : IItemVisibilityCache, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly ConcurrentDictionary<Guid, ItemViewer> _viewers = new();
    private readonly ConcurrentDictionary<Guid, long> _counters = new();
    private readonly Lock _sync = new();
    private readonly IDisposable[] _subscriptions;
    private long _epoch;

    public ItemVisibilityCache(IServiceProvider services, IEventBus events)
    {
        ArgumentNullException.ThrowIfNull(events);
        _services = services;
        _subscriptions =
        [
            events.Subscribe<ItemsScanned>(e => InvalidateItems(e.ItemIds)),
            events.Subscribe<ItemsRemoved>(e => InvalidateItems(e.ItemIds)),
        ];
    }

    public async ValueTask<ItemViewer?> GetViewerAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_viewers.TryGetValue(userId, out var cached))
            return cached;
        var before = Snapshot(userId);
        await using var db = await Contexts().CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var viewer = await LoadAsync(db, userId, cancellationToken).ConfigureAwait(false);
        return Store(userId, before, viewer);
    }

    public ItemViewer? GetViewer(Guid userId)
    {
        if (_viewers.TryGetValue(userId, out var cached))
            return cached;
        var before = Snapshot(userId);
        using var db = Contexts().CreateDbContext();
        var viewer = LoadAsync(db, userId, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return Store(userId, before, viewer);
    }

    public async ValueTask<bool> CanSeeItemAsync(Guid userId, Guid itemId, CancellationToken cancellationToken)
    {
        var viewer = await GetViewerAsync(userId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return false;
        await using var db = await Contexts().CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.VisibleItemsFor(viewer).AnyAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false);
    }

    public void InvalidateUser(Guid userId)
    {
        lock (_sync)
        {
            _counters.AddOrUpdate(userId, 1, (_, c) => c + 1);
            _viewers.TryRemove(userId, out _);
        }
    }

    public void InvalidateItems(IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        // Noch keine Item-Einträge (m1-age): Die Sicht je User hängt nicht an einzelnen Items.
    }

    public void InvalidateAll()
    {
        lock (_sync)
        {
            _epoch++;
            _viewers.Clear();
        }
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
    }

    internal int Count => _viewers.Count;

    private ItemViewer? Store(Guid userId, (long Counter, long Epoch) before, ItemViewer? viewer)
    {
        lock (_sync)
        {
            if (viewer is not null && Snapshot(userId) == before)
                _viewers[userId] = viewer;
        }
        return viewer;
    }

    private (long Counter, long Epoch) Snapshot(Guid userId) =>
        (_counters.TryGetValue(userId, out var counter) ? counter : 0, Interlocked.Read(ref _epoch));

    // DB erst beim Aufruf auflösen: Der OpenAPI-Export baut die Dienste ohne gültige Einstellungen.
    private IDbContextFactory<SnugshelfDbContext> Contexts() =>
        (IDbContextFactory<SnugshelfDbContext>)(_services.GetService(typeof(IDbContextFactory<SnugshelfDbContext>))
            ?? throw new InvalidOperationException("IDbContextFactory<SnugshelfDbContext> is not registered."));

    private static async ValueTask<ItemViewer?> LoadAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem)
            .Select(u => new { u.Role, u.MaxAge, u.UnratedPolicy }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null)
            return null;
        if (user.Role == UserRole.Admin)
            return ItemViewer.Admin(userId);
        var libraries = await db.UserLibraryAccess.AsNoTracking().Where(a => a.UserId == userId).Select(a => a.LibraryId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ItemViewer(userId, false, libraries.ToHashSet(), user.MaxAge, user.UnratedPolicy);
    }
}
