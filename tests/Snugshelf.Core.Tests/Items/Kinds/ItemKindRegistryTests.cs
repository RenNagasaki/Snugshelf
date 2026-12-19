using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Tests.Items.Kinds;

/// <summary>The item kind registry (D165) from handlers with the descriptors of work package decision 2.</summary>
public sealed class ItemKindRegistryTests
{
    private static readonly ItemKindDescriptor Movie = new(TestKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie);
    private static readonly ItemKindDescriptor Show = new(TestKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series);
    private static readonly ItemKindDescriptor Season = new(TestKinds.Season, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null);
    private static readonly ItemKindDescriptor Episode = new(TestKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Progress | ItemKindFlags.Listed, null);
    private static readonly ItemKindDescriptor Clip = new(TestKinds.Clip, ItemKindRole.Standalone, ItemKindFlags.FillerCapable, null);

    private sealed class Handler(string libraryType, params IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }

    private static ItemKindRegistry Video() => new([
        new Handler("clips", Clip),
        new Handler("movies", Movie),
        new Handler("shows", Show, Season, Episode),
        new Handler("youtube"),
    ]);

    [Fact]
    public void Kinds_of_two_handlers_are_described()
    {
        var registry = new ItemKindRegistry([new Handler("movies", Movie), new Handler("shows", Show, Season, Episode)]);

        Assert.Equal(Movie, registry.Describe(TestKinds.Movie));
        Assert.Equal(Episode, registry.Describe(TestKinds.Episode));
        Assert.Equal(ItemKindRole.SeriesGroup, registry.RoleOf(TestKinds.Season));
        Assert.Equal([TestKinds.Movie, TestKinds.Show, TestKinds.Season, TestKinds.Episode], registry.All);
    }

    [Fact]
    public void A_kind_with_two_different_descriptors_throws_naming_both_library_types()
    {
        var other = Movie with { Flags = ItemKindFlags.Progress };

        var error = Assert.Throws<InvalidOperationException>(() => new ItemKindRegistry([new Handler("movies", Movie), new Handler("testfilms", other)]));

        Assert.Equal("Item kind 'movie' is registered with different descriptors by library types 'movies' and 'testfilms'.", error.Message);
    }

    [Fact]
    public void A_kind_breaking_the_name_rule_is_refused_on_registration()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new ItemKindRegistry([new Handler("movies", Movie with { Kind = ItemKind.FromStored("Movie") })]));

        Assert.Equal(
            "Library type 'movies' registers the item kind 'Movie', which breaks the name rule (lowercase letters, digits and hyphens, at most 32).",
            error.Message);
    }

    [Fact]
    public void A_kind_registered_twice_by_one_handler_with_different_descriptors_throws()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new ItemKindRegistry([new Handler("movies", Movie, Movie with { ContentKind = null })]));

        Assert.Equal("Item kind 'movie' is registered with different descriptors by library types 'movies' and 'movies'.", error.Message);
    }

    [Fact]
    public void The_same_descriptor_twice_is_accepted()
    {
        var registry = new ItemKindRegistry([new Handler("movies", Movie), new Handler("testfilms", Movie with { })]);

        Assert.Equal([TestKinds.Movie], registry.All);
        Assert.Equal([Movie], registry.ForLibraryType("testfilms"));
        Assert.Equal(["movies", "testfilms"], registry.LibraryTypesWith(ItemKindRole.Standalone));
    }

    [Fact]
    public void A_kind_no_handler_registers_has_no_descriptor_role_or_flag()
    {
        var registry = new ItemKindRegistry([new Handler("movies", Movie)]);

        Assert.Null(registry.Describe(TestKinds.Clip));
        Assert.Null(registry.RoleOf(TestKinds.Clip));
        Assert.False(registry.Has(TestKinds.Clip, ItemKindFlags.Listed));
        Assert.DoesNotContain(TestKinds.Clip, registry.All);
    }

    [Fact]
    public void All_lists_listed_kinds_first_then_by_role_then_by_name()
    {
        Assert.Equal([TestKinds.Movie, TestKinds.Show, TestKinds.Season, TestKinds.Episode, TestKinds.Clip], Video().All);
    }

    [Fact]
    public void All_order_does_not_depend_on_registration_order()
    {
        var registry = new ItemKindRegistry([
            new Handler("shows", Episode, Season, Show),
            new Handler("youtube"),
            new Handler("clips", Clip),
            new Handler("movies", Movie),
        ]);

        Assert.Equal([TestKinds.Movie, TestKinds.Show, TestKinds.Season, TestKinds.Episode, TestKinds.Clip], registry.All);
    }

    [Fact]
    public void Role_sets_follow_the_roles()
    {
        var registry = Video();

        Assert.Equal([TestKinds.Movie, TestKinds.Episode, TestKinds.Clip], registry.Playable);
        Assert.Equal([TestKinds.Show, TestKinds.Season], registry.Containers);
        Assert.Equal([TestKinds.Movie, TestKinds.Show, TestKinds.Clip], registry.TopLevel);
        Assert.Equal([TestKinds.Season, TestKinds.Episode], registry.WithRole(ItemKindRole.SeriesGroup, ItemKindRole.SeriesEntry));
        Assert.Empty(registry.WithRole());
    }

    [Fact]
    public void Flag_and_content_lookups_reproduce_the_clip_exclusions()
    {
        var registry = Video();

        Assert.Equal([TestKinds.Movie, TestKinds.Show, TestKinds.Season, TestKinds.Episode], registry.WithFlag(ItemKindFlags.Listed));
        Assert.Equal([TestKinds.Movie, TestKinds.Episode], registry.WithFlag(ItemKindFlags.Progress));
        Assert.Equal([TestKinds.Movie, TestKinds.Episode], registry.WithFlag(ItemKindFlags.Progress | ItemKindFlags.Listed));
        Assert.Equal([TestKinds.Clip], registry.WithFlag(ItemKindFlags.FillerCapable));
        Assert.Equal([TestKinds.Movie], registry.WithContent(ContentKind.Movie));
        Assert.Equal([TestKinds.Show], registry.WithContent(ContentKind.Series));
        Assert.True(registry.Has(TestKinds.Episode, ItemKindFlags.Progress));
        Assert.False(registry.Has(TestKinds.Clip, ItemKindFlags.Progress));
        Assert.False(registry.Has(TestKinds.Movie, ItemKindFlags.Progress | ItemKindFlags.FillerCapable));
    }

    [Fact]
    public void A_flag_query_without_a_flag_is_refused()
    {
        var registry = Video();

        Assert.Throws<ArgumentOutOfRangeException>(() => registry.WithFlag(ItemKindFlags.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.Has(TestKinds.Movie, ItemKindFlags.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.LibraryTypesWith(ItemKindFlags.None));
    }

    [Fact]
    public void Library_type_capabilities_come_from_the_registered_kinds()
    {
        var registry = Video();

        Assert.Equal([Movie], registry.ForLibraryType("movies"));
        Assert.Equal([Show, Season, Episode], registry.ForLibraryType("shows"));
        Assert.Equal([Clip], registry.ForLibraryType("clips"));
        Assert.Empty(registry.ForLibraryType("youtube"));
        Assert.Empty(registry.ForLibraryType("unknown"));
        Assert.Equal(["clips", "movies"], registry.LibraryTypesWith(ItemKindRole.Standalone));
        Assert.Equal(["shows"], registry.LibraryTypesWith(ItemKindRole.Series));
        Assert.Equal(["shows"], registry.LibraryTypesWith(ItemKindRole.SeriesEntry));
        Assert.Equal(["movies", "shows"], registry.LibraryTypesWith(ItemKindFlags.Listed));
        Assert.Equal(["movies", "shows"], registry.LibraryTypesWith(ItemKindFlags.Progress));
        Assert.Equal(["clips"], registry.LibraryTypesWith(ItemKindFlags.FillerCapable));
    }

    [Fact]
    public void A_registry_without_kinds_is_empty()
    {
        var registry = new ItemKindRegistry([new Handler("youtube")]);

        Assert.Empty(registry.All);
        Assert.Empty(registry.Playable);
        Assert.Empty(registry.LibraryTypesWith(ItemKindRole.Standalone));
    }

    [Theory]
    [InlineData(ItemKindRole.Standalone, true, false, true)]
    [InlineData(ItemKindRole.Series, false, true, true)]
    [InlineData(ItemKindRole.SeriesGroup, false, true, false)]
    [InlineData(ItemKindRole.SeriesEntry, true, false, false)]
    public void Role_helpers_match_D165(ItemKindRole role, bool playable, bool container, bool topLevel)
    {
        Assert.Equal(playable, role.IsPlayable());
        Assert.Equal(container, role.IsContainer());
        Assert.Equal(topLevel, role.IsTopLevel());
    }
}
