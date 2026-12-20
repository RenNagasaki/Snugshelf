using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Tests.Items.Kinds;

/// <summary>
/// The frozen library type registry (D168 (2)): nothing is readable before the freeze, a name registered twice or a
/// second freeze is refused, the item kinds facade follows it, and each type gets the content kind of its top-level kinds.
/// </summary>
public sealed class LibraryTypeRegistryTests
{
    private static readonly ItemKindDescriptor Movie = new(TestKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie, "video-player");
    private static readonly ItemKindDescriptor Show = new(TestKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series);
    private static readonly ItemKindDescriptor Season = new(TestKinds.Season, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null);
    private static readonly ItemKindDescriptor Episode = new(TestKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Listed, ContentKind.Series);
    private static readonly ItemKindDescriptor Clip = new(TestKinds.Clip, ItemKindRole.Standalone, ItemKindFlags.FillerCapable, null);

    private sealed class Handler(string libraryType, params IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }

    [Fact]
    public void Every_member_and_the_kinds_facade_throw_before_the_freeze()
    {
        var registry = new LibraryTypeRegistry();
        var kinds = new RegisteredItemKinds(registry);
        const string Message = "The library types are read before start step 8a froze them.";

        Assert.False(registry.IsFrozen);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => registry.All).Message);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => registry.Find("movies")).Message);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => registry.ContentKindOf("movies")).Message);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => kinds.All).Message);
    }

    [Fact]
    public void After_the_freeze_types_kinds_and_content_kinds_follow_the_registration_order()
    {
        var registry = new LibraryTypeRegistry();
        var movies = new Handler("movies", Movie);
        var shows = new Handler("shows", Show, Season, Episode);
        var clips = new Handler("clips", Clip);

        registry.Freeze([movies, shows, clips]);

        Assert.True(registry.IsFrozen);
        Assert.Equal(["movies", "shows", "clips"], registry.All.Select(h => h.LibraryType));
        Assert.Same(shows, registry.Find("shows"));
        Assert.Null(registry.Find("books"));
        Assert.False(registry.IsRegistered("books"));
        Assert.Equal([TestKinds.Movie, TestKinds.Show, TestKinds.Season, TestKinds.Episode, TestKinds.Clip], new RegisteredItemKinds(registry).All);
        Assert.Equal(Movie, new RegisteredItemKinds(registry).Describe(TestKinds.Movie));
        Assert.Equal(
            [("movies", (ContentKind?)ContentKind.Movie), ("shows", ContentKind.Series), ("clips", null), ("books", null)],
            ((string[])["movies", "shows", "clips", "books"]).Select(t => (t, registry.ContentKindOf(t))));
    }

    [Fact]
    public void A_type_name_registered_twice_and_a_second_freeze_are_refused()
    {
        var twice = new LibraryTypeRegistry();
        var error = Assert.Throws<InvalidOperationException>(() => twice.Freeze([new Handler("movies", Movie), new Handler("movies")]));
        Assert.Equal("Library type 'movies' is registered twice.", error.Message);
        Assert.False(twice.IsFrozen);

        var registry = new LibraryTypeRegistry();
        registry.Freeze([new Handler("movies", Movie)]);
        Assert.Equal("The library types are frozen already.",
            Assert.Throws<InvalidOperationException>(() => registry.Freeze([new Handler("clips", Clip)])).Message);
        Assert.Equal(["movies"], registry.All.Select(h => h.LibraryType));
    }

    [Fact]
    public void Conflicting_kind_descriptors_are_refused_without_freezing()
    {
        var registry = new LibraryTypeRegistry();

        var error = Assert.Throws<InvalidOperationException>(() =>
            registry.Freeze([new Handler("movies", Movie), new Handler("films", Movie with { Engine = null })]));

        Assert.Equal("Item kind 'movie' is registered with different descriptors by library types 'movies' and 'films'.", error.Message);
        Assert.False(registry.IsFrozen);
    }

    [Fact]
    public void A_type_whose_top_level_kinds_name_two_content_kinds_or_none_gives_no_content_kind()
    {
        var mixed = new Handler("mixed", Movie, Show);
        var nested = new Handler("nested", Show with { ContentKind = null }, Episode);
        var twice = new Handler("twice", Movie, Clip with { ContentKind = ContentKind.Movie });

        Assert.Null(LibraryContentKinds.Of(mixed));
        Assert.Null(LibraryContentKinds.Of(nested));
        Assert.Equal(ContentKind.Movie, LibraryContentKinds.Of(twice));
    }
}
