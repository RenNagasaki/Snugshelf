using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Core.Tests.Items.Kinds;

/// <summary>
/// The metadata provider registry of one start (D169): freeze, the effective provider list of a library from its stored
/// list or its type's default, identity keys, the default ordering, and the canonical core setting keys.
/// </summary>
public sealed class MetadataProviderRegistryTests
{
    private static readonly ItemKindDescriptor Movie = new(TestKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie, "video-player");
    private static readonly ItemKindDescriptor Show = new(TestKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series);
    private static readonly ItemKindDescriptor Episode = new(TestKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Listed, ContentKind.Series);

    private sealed class Handler(string libraryType, IReadOnlyList<string> defaults, params IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IReadOnlyList<string> DefaultMetadataProviders => defaults;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }

    private static MetadataProviderRegistry Frozen()
    {
        var types = new LibraryTypeRegistry();
        types.Freeze(
        [
            new Handler("movies", ["nfo", "tmdb", "nfo"], Movie),
            new Handler("shows", ["nfo", "episodes-only", "tmdb", "missing"], Show, Episode),
        ]);
        var registry = new MetadataProviderRegistry(types);
        registry.Freeze(
        [
            new("nfo", null, [Movie.Kind.Value, Show.Kind.Value, Episode.Kind.Value], [], [], false),
            new("tmdb", null, [Movie.Kind.Value, Show.Kind.Value, Episode.Kind.Value], ["tmdb", "imdb"], ["aired", "dvd"], true),
            new("episodes-only", "org.example.a", [Episode.Kind.Value], ["imdb", "tvdb"], ["absolute"], false),
        ]);
        return registry;
    }

    [Fact]
    public void Every_member_throws_before_the_freeze_and_a_second_freeze_throws()
    {
        var types = new LibraryTypeRegistry();
        types.Freeze([new Handler("movies", ["nfo"], Movie)]);
        var registry = new MetadataProviderRegistry(types);
        const string Message = "The metadata providers are read before start step 8a froze them.";

        Assert.False(registry.IsFrozen);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => registry.All).Message);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => registry.EffectiveList("movies", null)).Message);
        Assert.Equal(Message, Assert.Throws<InvalidOperationException>(() => registry.DefaultOrdering("movies", null)).Message);
        registry.Freeze([]);
        Assert.Throws<InvalidOperationException>(() => registry.Freeze([]));
    }

    [Fact]
    public void An_id_registered_twice_refuses_the_freeze()
    {
        var registry = new MetadataProviderRegistry(new LibraryTypeRegistry());

        Assert.Throws<InvalidOperationException>(() =>
            registry.Freeze([new("nfo", null, ["movie"], [], [], false), new("nfo", "org.example.a", ["movie"], [], [], false)]));
        Assert.False(registry.IsFrozen);
    }

    [Fact]
    public void The_default_list_keeps_registered_providers_that_serve_a_kind_once_in_order()
    {
        var registry = Frozen();

        Assert.Equal(["nfo", "tmdb"], registry.EffectiveList("movies", null).Select(p => p.Id));
        Assert.Equal(["nfo", "episodes-only", "tmdb"], registry.EffectiveList("shows", null).Select(p => p.Id));
        Assert.Empty(registry.EffectiveList("books", null));
    }

    [Fact]
    public void A_stored_list_replaces_the_default_and_an_empty_one_names_no_provider()
    {
        var registry = Frozen();

        Assert.Equal(["tmdb"], registry.EffectiveList("movies", Providers("tmdb", "episodes-only", "missing")).Select(p => p.Id));
        Assert.Empty(registry.EffectiveList("movies", Providers()));
        Assert.Equal(["nfo", "tmdb"],
            registry.EffectiveList("movies", new JsonObject { [CoreLibrarySettings.MetadataProviders] = new JsonArray("tmdb", 3) }).Select(p => p.Id));
    }

    [Fact]
    public void Identity_keys_are_the_union_of_the_effective_providers_in_order()
    {
        var registry = Frozen();

        Assert.Equal(["imdb", "tvdb", "tmdb"], registry.IdentityKeys("shows", Providers("episodes-only", "tmdb")));
        Assert.Empty(registry.IdentityKeys("movies", Providers("nfo")));
    }

    [Fact]
    public void The_default_ordering_is_the_first_ordering_of_the_first_effective_provider_with_orderings()
    {
        var registry = Frozen();

        Assert.Equal(
            ("episodes-only.absolute", "tmdb.aired", EpisodeOrderingRules.File, EpisodeOrderingRules.File),
            (registry.DefaultOrdering("shows", null), registry.DefaultOrdering("shows", Providers("nfo", "tmdb")),
                registry.DefaultOrdering("shows", Providers("nfo")), registry.DefaultOrdering("books", null)));
        Assert.Equal("tmdb.aired", registry.DefaultOrdering(new Library { Name = "Shows", Type = "shows", Settings = """{"MetadataProviders":["tmdb"]}""" }));
    }

    /// <summary>A start without <c>nfo</c> and <c>tmdb</c>; <c>papers</c> is a type without content kinds.</summary>
    private static MetadataProviderRegistry WithoutReserved()
    {
        var types = new LibraryTypeRegistry();
        types.Freeze(
        [
            new Handler("shows", ["nfo", "tmdb", "missing"], Show, Episode),
            new Handler("papers", ["tmdb"], new ItemKindDescriptor(ItemKind.Parse("paper"), ItemKindRole.Standalone, ItemKindFlags.Listed, null)),
        ]);
        var registry = new MetadataProviderRegistry(types);
        registry.Freeze([new("absolute", "org.example.a", [Episode.Kind.Value], ["imdb", "absolute"], ["absolute"], false)]);
        return registry;
    }

    [Fact]
    public void A_listed_reserved_provider_that_is_not_registered_keeps_its_ordering_and_identity_keys_and_stays_off_the_effective_list()
    {
        var registry = WithoutReserved();

        Assert.Empty(registry.EffectiveList("shows", null));
        Assert.Equal(["nfo", "tmdb"], registry.AbsentReserved("shows", null).Select(p => p.Id));
        Assert.Equal(["tmdb", "imdb", "tvdb"], registry.IdentityKeys("shows", null));
        Assert.Equal("tmdb.aired", registry.DefaultOrdering("shows", null));
        Assert.Equal(["imdb", "absolute", "tmdb", "tvdb"], registry.IdentityKeys("shows", Providers("absolute", "tmdb")));
        Assert.Equal(("absolute.absolute", "tmdb.aired"),
            (registry.DefaultOrdering("shows", Providers("absolute", "tmdb")), registry.DefaultOrdering("shows", Providers("tmdb", "absolute"))));
    }

    [Fact]
    public void A_reserved_provider_the_library_does_not_list_or_that_never_serves_its_type_adds_nothing()
    {
        var registry = WithoutReserved();

        foreach (var (type, settings) in new[] { ("shows", Providers("nfo", "missing")), ("shows", Providers()), ("papers", null), ("gone", Providers("tmdb")) })
        {
            Assert.Empty(registry.IdentityKeys(type, settings));
            Assert.Equal(EpisodeOrderingRules.File, registry.DefaultOrdering(type, settings));
        }
        Assert.Empty(registry.AbsentReserved("papers", null));
        Assert.Empty(Frozen().AbsentReserved("shows", null));
    }

    [Fact]
    public void The_key_order_is_the_registry_order_and_absent_reserved_keys_lead_it()
    {
        Assert.Equal(["tmdb", "imdb", "tvdb"], Frozen().KeyOrder);
        Assert.Equal(["tmdb", "imdb", "tvdb", "absolute"], WithoutReserved().KeyOrder);
    }

    [Fact]
    public void Built_ins_are_first_party_and_an_addon_only_when_the_host_says_so()
    {
        MetadataProviderInfo addon = new("absolute", "org.example.a", ["episode"], [], [], false);

        Assert.Equal((true, false, true), (Frozen().Find("tmdb")!.FirstParty, addon.FirstParty, (addon with { FirstParty = true }).FirstParty));
    }

    [Fact]
    public void Core_keys_are_canonical_for_every_type_and_other_keys_only_for_built_in_types()
    {
        var settings = new JsonObject
        {
            ["metadataProviders"] = new JsonArray("bookdb"),
            ["episodeOrdering"] = "bookdb.volume",
            ["fileNumbering"] = "file",
            ["language"] = "de",
            ["shelfColor"] = "red",
        };

        Assert.Equal(["MetadataProviders", "EpisodeOrdering", "FileNumbering", "Language", "shelfColor"],
            CoreLibrarySettings.Canonicalize(settings, allKeys: false).Select(p => p.Key));
        Assert.Equal(["MetadataProviders", "EpisodeOrdering", "FileNumbering", "Language", "ShelfColor"],
            CoreLibrarySettings.Canonicalize(settings, allKeys: true).Select(p => p.Key));
        Assert.Equal("[\"bookdb\"]", CoreLibrarySettings.Canonicalize(settings, allKeys: false)["MetadataProviders"]!.ToJsonString());
    }

    [Fact]
    public void Provider_lists_compare_by_ids_in_order()
    {
        Assert.Equal(
            (false, false, true, true, true),
            (CoreLibrarySettings.ProvidersChanged(null, new JsonObject()), CoreLibrarySettings.ProvidersChanged(Providers("a", "b"), Providers("a", "b")),
                CoreLibrarySettings.ProvidersChanged(Providers("a", "b"), Providers("b", "a")), CoreLibrarySettings.ProvidersChanged(null, Providers()),
                CoreLibrarySettings.ProvidersChanged(Providers("a"), null)));
    }

    private static JsonObject Providers(params string[] ids) =>
        new() { [CoreLibrarySettings.MetadataProviders] = new JsonArray([.. ids.Select(id => (JsonNode)id)]) };
}
