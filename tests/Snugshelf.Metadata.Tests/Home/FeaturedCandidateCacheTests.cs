using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Metadata.Home;

namespace Snugshelf.Metadata.Tests.Home;

/// <summary>
/// Concurrency, invalidation and the per-viewer filter of <see cref="FeaturedCandidateCache"/> (D154) with a gated loader.
/// The database side (equality with <see cref="FeaturedHub.CandidatesAsync"/>, write paths) is in the integration tests.
/// </summary>
public sealed class FeaturedCandidateCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid LibraryA = Guid.Parse("0193a1b2-0000-7000-8000-00000000000a");

    private static readonly Guid LibraryB = Guid.Parse("0193a1b2-0000-7000-8000-00000000000b");

    private static Guid Id(int n) => Guid.Parse($"0193a1b2-0000-7000-8000-{n:x12}");

    private static LibraryCandidates Movies(Guid library, params int[] ids) => new(library, [.. ids.Select(n => new CandidateMovie(Id(n), null))], []);

    private static readonly ItemViewer Admin = ItemViewer.Admin(Guid.Empty);

    private sealed class Bus : IEventBus
    {
        private readonly List<(Type Type, Action<IDomainEvent> Handler)> _handlers = [];

        public void Publish(IDomainEvent domainEvent)
        {
            foreach (var (type, handler) in _handlers.ToList())
            {
                if (type.IsInstanceOfType(domainEvent))
                    handler(domainEvent);
            }
        }

        public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent
        {
            var entry = (typeof(TEvent), (Action<IDomainEvent>)(e => handler((TEvent)e)));
            _handlers.Add(entry);
            return new Unsubscribe(() => _handlers.Remove(entry));
        }

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }

    /// <summary>Each load waits for its own gate; the test releases it with the set to return.</summary>
    private sealed class GatedLoader : IFeaturedCandidateLoader
    {
        private readonly List<TaskCompletionSource<LibraryCandidates>> _loads = [];

        public int Count
        {
            get
            {
                lock (_loads)
                    return _loads.Count;
            }
        }

        public Task<LibraryCandidates> LoadAsync(Guid libraryId, CancellationToken cancellationToken)
        {
            var gate = new TaskCompletionSource<LibraryCandidates>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_loads)
                _loads.Add(gate);
            return gate.Task;
        }

        public void Release(int load, LibraryCandidates result)
        {
            lock (_loads)
                _loads[load].SetResult(result);
        }

        public void Fail(int load, Exception error)
        {
            lock (_loads)
                _loads[load].SetException(error);
        }
    }

    /// <summary>Loader that answers at once with a fixed set per library and counts its loads.</summary>
    private sealed class FixedLoader(params LibraryCandidates[] sets) : IFeaturedCandidateLoader
    {
        public int Count { get; private set; }

        public Task<LibraryCandidates> LoadAsync(Guid libraryId, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(sets.Single(s => s.LibraryId == libraryId));
        }
    }

    private static async Task<Guid[]> SortedAsync(ValueTask<List<Guid>> candidates) => [.. (await candidates).Order()];

    [Fact]
    public async Task A_load_that_overlaps_an_invalidation_serves_its_waiters_but_is_not_stored()
    {
        var loader = new GatedLoader();
        using var cache = new FeaturedCandidateCache(loader, new Bus());

        var first = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        var joined = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        Assert.Equal(1, loader.Count);
        cache.Invalidate(LibraryA);
        var afterInvalidation = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        Assert.Equal(2, loader.Count);

        loader.Release(0, Movies(LibraryA, 1));
        Assert.Equal([Id(1)], await first);
        Assert.Equal([Id(1)], await joined);
        Assert.False(afterInvalidation.IsCompleted);
        loader.Release(1, Movies(LibraryA, 2));
        Assert.Equal([Id(2)], await afterInvalidation);

        Assert.Equal([Id(2)], await cache.CandidatesAsync(Admin, [LibraryA], Ct));
        Assert.Equal(2, loader.Count);
    }

    [Fact]
    public async Task A_load_finished_before_the_invalidation_is_stored_until_the_invalidation()
    {
        var loader = new GatedLoader();
        using var cache = new FeaturedCandidateCache(loader, new Bus());

        var first = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        loader.Release(0, Movies(LibraryA, 1));
        Assert.Equal([Id(1)], await first);
        Assert.Equal([Id(1)], await cache.CandidatesAsync(Admin, [LibraryA], Ct));
        Assert.Equal(1, loader.Count);

        cache.Invalidate(LibraryA);
        var second = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        Assert.Equal(2, loader.Count);
        loader.Release(1, Movies(LibraryA, 2));
        Assert.Equal([Id(2)], await second);
    }

    [Fact]
    public async Task A_failed_load_reaches_its_callers_and_the_next_call_loads_again()
    {
        var loader = new GatedLoader();
        using var cache = new FeaturedCandidateCache(loader, new Bus());

        var failing = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        loader.Fail(0, new InvalidOperationException("database down"));
        Assert.Equal("database down", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await failing)).Message);

        var next = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        Assert.Equal(2, loader.Count);
        loader.Release(1, Movies(LibraryA, 3));
        Assert.Equal([Id(3)], await next);
    }

    [Fact]
    public async Task A_cancelled_caller_does_not_cancel_the_load_of_the_others()
    {
        var loader = new GatedLoader();
        using var cache = new FeaturedCandidateCache(loader, new Bus());
        using var cancel = new CancellationTokenSource();

        var cancelled = cache.CandidatesAsync(Admin, [LibraryA], cancel.Token);
        var other = cache.CandidatesAsync(Admin, [LibraryA], Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cancelled);

        loader.Release(0, Movies(LibraryA, 4));
        Assert.Equal([Id(4)], await other);
        Assert.Equal([Id(4)], await cache.CandidatesAsync(Admin, [LibraryA], Ct));
        Assert.Equal(1, loader.Count);
    }

    public static TheoryData<string> Events => ["scanned", "changed", "removed", "merged", "identity", "availability"];

    private static IDomainEvent EventFor(string name, Guid library) => name switch
    {
        "scanned" => new ItemsScanned(library, [Id(1)]),
        "changed" => new ItemsChanged(library, [Id(1)]),
        "removed" => new ItemsRemoved(library, [Id(1)]),
        "merged" => new ItemsMerged(library, [new MergedItem(Id(9), Id(1))]),
        "identity" => new ItemIdentityChanged(library, [Id(1)]),
        _ => new LibraryAvailabilityChanged(library),
    };

    [Theory]
    [MemberData(nameof(Events))]
    public async Task Every_trigger_event_drops_only_its_own_library(string name)
    {
        var bus = new Bus();
        var loader = new FixedLoader(Movies(LibraryA, 1), Movies(LibraryB, 2));
        using var cache = new FeaturedCandidateCache(loader, bus);
        Assert.Equal([Id(1), Id(2)], await SortedAsync(cache.CandidatesAsync(Admin, [LibraryA, LibraryB], Ct)));
        Assert.Equal(2, loader.Count);

        bus.Publish(EventFor(name, LibraryA));
        await cache.CandidatesAsync(Admin, [LibraryA, LibraryB], Ct);

        Assert.Equal(3, loader.Count);
    }

    [Fact]
    public async Task Other_events_keep_the_entry_and_dispose_unsubscribes()
    {
        var bus = new Bus();
        var loader = new FixedLoader(Movies(LibraryA, 1));
        var cache = new FeaturedCandidateCache(loader, bus);
        await cache.CandidatesAsync(Admin, [LibraryA], Ct);

        bus.Publish(new ClipTagsChanged([Id(1)]));
        bus.Publish(new FilesDeleted(LibraryA, [Id(5)]));
        await cache.CandidatesAsync(Admin, [LibraryA], Ct);
        Assert.Equal(1, loader.Count);

        cache.Dispose();
        bus.Publish(new ItemsChanged(LibraryA, [Id(1)]));
        await cache.CandidatesAsync(Admin, [LibraryA], Ct);
        Assert.Equal(1, loader.Count);
    }

    [Fact]
    public async Task The_viewer_filter_applies_library_access_and_the_rating_rule_to_movies_and_episode_pairs()
    {
        var a = new LibraryCandidates(LibraryA,
            [new CandidateMovie(Id(1), null), new CandidateMovie(Id(2), 6), new CandidateMovie(Id(3), 12), new CandidateMovie(Id(4), 16)],
            [
                new CandidateShow(Id(10), 6, [new EpisodeRatings(6, 18), new EpisodeRatings(16, 6)]),
                new CandidateShow(Id(11), 6, [new EpisodeRatings(6, 18), new EpisodeRatings(6, 6)]),
                new CandidateShow(Id(12), 16, [new EpisodeRatings(6, 6)]),
                new CandidateShow(Id(13), 6, [new EpisodeRatings(6, null)]),
            ]);
        var b = Movies(LibraryB, 20);
        using var cache = new FeaturedCandidateCache(new FixedLoader(a, b), new Bus());
        var both = new HashSet<Guid> { LibraryA, LibraryB };

        Assert.Equal([Id(1), Id(2), Id(3), Id(4), Id(10), Id(11), Id(12), Id(13), Id(20)], await SortedAsync(cache.CandidatesAsync(Admin, [LibraryA, LibraryB], Ct)));
        var admin12 = ItemViewer.Admin(Guid.Empty) with { MaxAge = 12, UnratedPolicy = UnratedPolicy.Hide };
        Assert.Equal(9, (await cache.CandidatesAsync(admin12, [LibraryA, LibraryB], Ct)).Count);

        var shown = new ItemViewer(Guid.Empty, false, both, 12, UnratedPolicy.Show);
        Assert.Equal([Id(1), Id(2), Id(3), Id(11), Id(13), Id(20)], await SortedAsync(cache.CandidatesAsync(shown, [LibraryA, LibraryB], Ct)));
        var hidden = new ItemViewer(Guid.Empty, false, both, 12, UnratedPolicy.Hide);
        Assert.Equal([Id(2), Id(3), Id(11)], await SortedAsync(cache.CandidatesAsync(hidden, [LibraryA, LibraryB], Ct)));
        var onlyA = new ItemViewer(Guid.Empty, false, new HashSet<Guid> { LibraryA }, null, UnratedPolicy.Show);
        Assert.Equal([Id(1), Id(2), Id(3), Id(4), Id(10), Id(11), Id(12), Id(13)], await SortedAsync(cache.CandidatesAsync(onlyA, [LibraryA, LibraryB], Ct)));
        var none = new ItemViewer(Guid.Empty, false, new HashSet<Guid>(), null, UnratedPolicy.Show);
        Assert.Empty(await cache.CandidatesAsync(none, [LibraryA, LibraryB], Ct));
    }
}
