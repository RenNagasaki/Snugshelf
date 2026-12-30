using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Core.Tests.Catalogue;

/// <summary>The catalogue provider registry of one start (D169): freeze, title checks and the catalogue id of an item.</summary>
public sealed class CatalogueProviderRegistryTests
{
    private static CatalogueProviderRegistry Frozen()
    {
        var registry = new CatalogueProviderRegistry();
        registry.Freeze(
        [
            new CatalogueProviderInfo("tmdb", null, key => key.All(char.IsAsciiDigit)),
            new CatalogueProviderInfo("bookdb", "org.example.books", key => key.Length <= 12),
        ]);
        return registry;
    }

    [Fact]
    public void Every_member_throws_before_the_freeze_and_a_second_freeze_throws()
    {
        var registry = new CatalogueProviderRegistry();

        Assert.False(registry.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => registry.All);
        Assert.Throws<InvalidOperationException>(() => registry.Find("tmdb"));
        Assert.Throws<InvalidOperationException>(() => registry.CheckTitle(CatalogueId.Parse("tmdb:603")));
        registry.Freeze([]);
        Assert.True(registry.IsFrozen);
        Assert.Throws<InvalidOperationException>(() => registry.Freeze([]));
    }

    [Fact]
    public void An_id_registered_twice_refuses_the_freeze()
    {
        var registry = new CatalogueProviderRegistry();

        Assert.Throws<InvalidOperationException>(() =>
            registry.Freeze([new CatalogueProviderInfo("tmdb", null, _ => true), new CatalogueProviderInfo("tmdb", "org.example.a", _ => true)]));
        Assert.False(registry.IsFrozen);
    }

    [Theory]
    [InlineData("tmdb:603", CatalogueTitleCheck.Served)]
    [InlineData("tmdb:abc", CatalogueTitleCheck.Invalid)]
    [InlineData("bookdb:long-road", CatalogueTitleCheck.Served)]
    [InlineData("bookdb:a-very-long-road", CatalogueTitleCheck.Invalid)]
    [InlineData("tvdb:81189", CatalogueTitleCheck.NotServed)]
    public void A_title_is_served_only_by_a_registered_provider_that_accepts_its_key(string id, CatalogueTitleCheck expected)
    {
        var registry = Frozen();

        Assert.Equal((expected, expected == CatalogueTitleCheck.Served), (registry.CheckTitle(CatalogueId.Parse(id)), registry.ServesTitle(CatalogueId.Parse(id))));
    }

    [Fact]
    public void The_default_id_is_invalid()
    {
        Assert.Equal(CatalogueTitleCheck.Invalid, Frozen().CheckTitle(default));
    }

    [Fact]
    public void The_catalogue_id_of_an_item_is_the_first_provider_in_registry_order_with_a_valid_id()
    {
        var registry = Frozen();

        Assert.Equal(CatalogueId.Parse("tmdb:603"),
            registry.CatalogueIdOf([new("bookdb", "long-road"), new("imdb", "tt0133093"), new("tmdb", "603")]));
        Assert.Equal(CatalogueId.Parse("bookdb:long-road"), registry.CatalogueIdOf([new("tmdb", "x603"), new("bookdb", "long-road")]));
        Assert.Null(registry.CatalogueIdOf([new("imdb", "tt0133093"), new("tmdb", "")]));
    }

    [Fact]
    public void An_item_keeps_the_catalogue_id_of_a_reserved_provider_that_is_not_registered_and_its_titles_are_not_served()
    {
        var registry = new CatalogueProviderRegistry();
        registry.Freeze([new CatalogueProviderInfo("bookdb", "org.example.books", key => key.Length <= 12)]);

        Assert.Equal(["tmdb", "bookdb"], registry.ItemIdProviders);
        Assert.Equal(["tmdb", "bookdb"], Frozen().ItemIdProviders);
        Assert.Equal(CatalogueId.Parse("tmdb:603"), registry.CatalogueIdOf([new("bookdb", "long-road"), new("tmdb", "603")]));
        Assert.Equal(CatalogueId.Parse("bookdb:long-road"), registry.CatalogueIdOf([new("tmdb", "0603"), new("bookdb", "long-road")]));
        Assert.Null(registry.CatalogueIdOf([new("imdb", "tt0133093"), new("tvdb", "81189"), new("nfo", "1"), new("tmdb", "x603")]));
        Assert.Equal((CatalogueTitleCheck.NotServed, false), (registry.CheckTitle(CatalogueId.Parse("tmdb:603")), registry.ServesTitle(CatalogueId.Parse("tmdb:603"))));
    }

    [Fact]
    public void A_registered_reserved_provider_decides_about_its_keys_itself()
    {
        var registry = new CatalogueProviderRegistry();
        registry.Freeze([new CatalogueProviderInfo("tmdb", "snugshelf.tmdb", key => key == "x603")]);

        Assert.Equal((CatalogueId.Parse("tmdb:x603"), (CatalogueId?)null), (registry.CatalogueIdOf([new("tmdb", "x603")]), registry.CatalogueIdOf([new("tmdb", "603")])));
    }

    [Fact]
    public void Active_providers_are_those_of_the_snapshot_in_registry_order()
    {
        var registry = Frozen();
        var snapshot = new ProviderSnapshot(new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(["bookdb", "gone"], StringComparer.Ordinal));

        Assert.Equal(["bookdb"], registry.Active(snapshot).Select(p => p.Id));
        Assert.Equal((true, false), (registry.AnyActive(snapshot), registry.AnyActive(ProviderSnapshot.None)));
    }
}
