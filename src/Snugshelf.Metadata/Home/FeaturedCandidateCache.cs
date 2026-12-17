using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// <see cref="IFeaturedCandidateCache"/> (one instance, D26): one slot per library, loaded on demand by
/// <see cref="IFeaturedCandidateLoader"/>, at most one load per library at a time. The slot is the generation: an
/// invalidation removes it, so a load that overlaps an invalidation completes for the callers already waiting on it but
/// is never stored, and the next call starts a new load. Removing the slot also drops libraries that no longer exist.
/// Invalidated by <see cref="ItemsScanned"/>, <see cref="ItemsChanged"/>, <see cref="ItemsRemoved"/>,
/// <see cref="ItemsMerged"/>, <see cref="ItemIdentityChanged"/> and <see cref="LibraryAvailabilityChanged"/>.
/// Library access and age limits of users need no invalidation: they are applied per viewer.
/// </summary>
public sealed class FeaturedCandidateCache : IFeaturedCandidateCache, IDisposable
{
    private readonly IFeaturedCandidateLoader _loader;
    private readonly Dictionary<Guid, Slot> _slots = [];
    private readonly Lock _sync = new();
    private readonly IDisposable[] _subscriptions;

    public FeaturedCandidateCache(IFeaturedCandidateLoader loader, IEventBus events)
    {
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(events);
        _loader = loader;
        _subscriptions =
        [
            events.Subscribe<ItemsScanned>(e => Invalidate(e.LibraryId)),
            events.Subscribe<ItemsChanged>(e => Invalidate(e.LibraryId)),
            events.Subscribe<ItemsRemoved>(e => Invalidate(e.LibraryId)),
            events.Subscribe<ItemsMerged>(e => Invalidate(e.LibraryId)),
            events.Subscribe<ItemIdentityChanged>(e => Invalidate(e.LibraryId)),
            events.Subscribe<LibraryAvailabilityChanged>(e => Invalidate(e.LibraryId)),
        ];
    }

    public async ValueTask<List<Guid>> CandidatesAsync(ItemViewer viewer, IReadOnlyCollection<Guid> libraries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(libraries);
        var result = new List<Guid>();
        foreach (var libraryId in libraries.Distinct())
        {
            if (!viewer.IsAdmin && !viewer.LibraryIds.Contains(libraryId))
                continue;
            var candidates = await GetAsync(libraryId, cancellationToken).ConfigureAwait(false);
            candidates.AddVisible(viewer, result);
        }
        return result;
    }

    public void Invalidate(Guid libraryId)
    {
        lock (_sync)
            _slots.Remove(libraryId);
    }

    internal async ValueTask<LibraryCandidates> GetAsync(Guid libraryId, CancellationToken cancellationToken)
    {
        Slot? slot;
        var owner = false;
        lock (_sync)
        {
            if (_slots.TryGetValue(libraryId, out slot))
            {
                if (slot.Value is { } cached)
                    return cached;
            }
            else
            {
                slot = new Slot();
                _slots[libraryId] = slot;
                owner = true;
            }
        }
        if (owner)
            _ = LoadAsync(libraryId, slot);
        return await slot.Loaded.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // The load must not end with the token of the caller that started it: other callers may wait on it.
    private async Task LoadAsync(Guid libraryId, Slot slot)
    {
        try
        {
            var loaded = await _loader.LoadAsync(libraryId, CancellationToken.None).ConfigureAwait(false);
            lock (_sync)
            {
                if (_slots.TryGetValue(libraryId, out var current) && current == slot)
                    slot.Value = loaded;
            }
            slot.Loaded.SetResult(loaded);
        }
#pragma warning disable CA1031 // The failure goes to every waiting caller through the slot; the next call loads again.
        catch (Exception e)
#pragma warning restore CA1031
        {
            lock (_sync)
            {
                if (_slots.TryGetValue(libraryId, out var current) && current == slot)
                    _slots.Remove(libraryId);
            }
            slot.Loaded.SetException(e);
        }
    }

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
    }

    private sealed class Slot
    {
        public TaskCompletionSource<LibraryCandidates> Loaded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LibraryCandidates? Value { get; set; }
    }
}

/// <summary>
/// <see cref="IFeaturedCandidateLoader"/> on the database: the system view <c>VisibleItemsFor(ItemViewer.Admin(...))</c> of
/// one library (not removed, library not being deleted, every rating), three queries. The context factory is resolved on
/// the call: the OpenAPI export builds the services without a database.
/// </summary>
public sealed class FeaturedCandidateLoader(IServiceProvider services, IItemKinds kinds) : IFeaturedCandidateLoader
{
    public async Task<LibraryCandidates> LoadAsync(Guid libraryId, CancellationToken cancellationToken)
    {
        var contexts = (IDbContextFactory<SnugshelfDbContext>)(services.GetService(typeof(IDbContextFactory<SnugshelfDbContext>))
            ?? throw new InvalidOperationException("IDbContextFactory<SnugshelfDbContext> is not registered."));
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var visible = db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty)).Where(i => i.LibraryId == libraryId);
        var standalone = kinds.ListedWithRole(ItemKindRole.Standalone);
        var series = kinds.WithRole(ItemKindRole.Series);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var movies = await visible.Where(i => standalone.Contains(i.Kind)).Select(i => new CandidateMovie(i.Id, i.EffectiveAgeRating))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var shows = await visible.Where(i => series.Contains(i.Kind)).Select(i => new { i.Id, i.EffectiveAgeRating })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var seasons = visible.Where(i => groups.Contains(i.Kind));
        var episodes = visible.Where(i => entries.Contains(i.Kind));
        var pairs = await seasons.Join(episodes, s => (Guid?)s.Id, e => e.ParentId, (s, e) => new { ShowId = s.ParentId, Season = s.EffectiveAgeRating, Episode = e.EffectiveAgeRating })
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        var byShow = pairs.Where(p => p.ShowId != null).ToLookup(p => p.ShowId!.Value, p => new EpisodeRatings(p.Season, p.Episode));
        return new LibraryCandidates(libraryId, movies,
            [.. shows.Where(s => byShow.Contains(s.Id)).Select(s => new CandidateShow(s.Id, s.EffectiveAgeRating, [.. byShow[s.Id]]))]);
    }
}
