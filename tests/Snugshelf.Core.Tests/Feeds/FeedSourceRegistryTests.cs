using Snugshelf.Core.Feeds;

namespace Snugshelf.Core.Tests.Feeds;

/// <summary>The feed source registry (decision 12 of plan <c>m8-ext-import-feeds</c>): freeze, order, availability, library types.</summary>
public sealed class FeedSourceRegistryTests
{
    private static readonly FeedSourceInfo Alpha = new("org.example.a", "casts", ["casts", "radio"]);
    private static readonly FeedSourceInfo Beta = new("org.example.b", "pods", ["radio"]);
    private static readonly FeedSourceInfo Gamma = new("org.example.c", "news", ["news"]);

    private static FeedSourceSnapshot Snapshot(params string[] addons) => new(addons.ToHashSet(StringComparer.Ordinal));

    private static FeedSourceRegistry Frozen()
    {
        var registry = new FeedSourceRegistry();
        registry.Freeze([Alpha, Beta, Gamma]);
        return registry;
    }

    [Fact]
    public void Every_member_throws_before_the_freeze_and_a_second_freeze_throws()
    {
        var registry = new FeedSourceRegistry();
        const string Early = "The feed source registry is read before start step 8a froze it.";

        Assert.False(registry.IsFrozen);
        Assert.Equal(Early, Assert.Throws<InvalidOperationException>(() => registry.All).Message);
        Assert.Equal(Early, Assert.Throws<InvalidOperationException>(() => registry.Find(Alpha.AddonId)).Message);
        Assert.Equal(Early, Assert.Throws<InvalidOperationException>(() => registry.Available(FeedSourceSnapshot.None)).Message);
        Assert.Equal(Early, Assert.Throws<InvalidOperationException>(() => registry.ForLibraryType("radio", FeedSourceSnapshot.None)).Message);

        registry.Freeze([Alpha]);

        Assert.True(registry.IsFrozen);
        Assert.Equal("The feed source registry is frozen already.", Assert.Throws<InvalidOperationException>(() => registry.Freeze([Beta])).Message);
        Assert.Equal([Alpha], registry.All);
    }

    [Fact]
    public void A_second_source_of_one_addon_and_a_source_without_library_types_stop_the_freeze()
    {
        var twice = Assert.Throws<InvalidOperationException>(() => new FeedSourceRegistry().Freeze([Alpha, Alpha with { Name = "other" }]));
        var empty = Assert.Throws<InvalidOperationException>(() => new FeedSourceRegistry().Freeze([Beta with { LibraryTypes = [] }]));

        Assert.Equal("The addon org.example.a registers a second feed source 'other'.", twice.Message);
        Assert.Equal("The feed source 'pods' of org.example.b serves no library type.", empty.Message);
    }

    [Fact]
    public void Availability_follows_the_snapshot_and_keeps_registry_order()
    {
        var registry = Frozen();
        var withoutBeta = Snapshot(Alpha.AddonId, Gamma.AddonId);

        Assert.Equal([Alpha, Beta, Gamma], registry.All);
        Assert.Equal([Alpha, Beta, Gamma], registry.Available(Snapshot(Gamma.AddonId, Beta.AddonId, Alpha.AddonId)));
        Assert.Equal([Alpha, Gamma], registry.Available(withoutBeta));
        Assert.Empty(registry.Available(FeedSourceSnapshot.None));
        Assert.Equal(Beta, registry.Find(Beta.AddonId));
        Assert.Null(registry.AvailableFor(withoutBeta, Beta.AddonId));
        Assert.Equal(Gamma, registry.AvailableFor(withoutBeta, Gamma.AddonId));
        Assert.Null(registry.Find("org.example.none"));
        Assert.Null(registry.AvailableFor(withoutBeta, "org.example.none"));
    }

    [Fact]
    public void Sources_for_a_library_type_are_the_available_ones_serving_it_in_registry_order()
    {
        var registry = Frozen();
        var all = Snapshot(Alpha.AddonId, Beta.AddonId, Gamma.AddonId);

        Assert.Equal([Alpha, Beta], registry.ForLibraryType("radio", all));
        Assert.Equal([Beta], registry.ForLibraryType("radio", Snapshot(Beta.AddonId, Gamma.AddonId)));
        Assert.Equal([Alpha], registry.ForLibraryType("casts", all));
        Assert.Empty(registry.ForLibraryType("Radio", all));
        Assert.Empty(registry.ForLibraryType("movies", all));
    }
}
