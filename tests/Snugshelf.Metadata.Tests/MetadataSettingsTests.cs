using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Nfo;

namespace Snugshelf.Metadata.Tests;

public sealed class MetadataSettingsTests
{
    private static readonly ItemKindDescriptor MovieKind = new(TestKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie);
    private static readonly ItemKindDescriptor ShowKind = new(TestKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series);
    private static readonly ItemKindDescriptor SeasonKind = new(TestKinds.Season, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null);
    private static readonly ItemKindDescriptor EpisodeKind = new(TestKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Progress | ItemKindFlags.Listed, null);

    /// <summary>
    /// Movies and shows default to <c>nfo, tmdb</c>; <c>tmdb</c> orders <c>aired</c>, <c>offline</c> (inactive) orders
    /// <c>dvd</c>, <c>books</c> serves no video kind.
    /// </summary>
    private static readonly MetadataSettingsValidator Validator = NewValidator();

    private static MetadataSettingsValidator NewValidator()
    {
        var types = new LibraryTypeRegistry();
        types.Freeze(
        [
            new KindsHandler(LibraryTypeNames.Movies, ["nfo", "tmdb"], [MovieKind]),
            new KindsHandler(LibraryTypeNames.Shows, ["nfo", "tmdb"], [ShowKind, SeasonKind, EpisodeKind]),
        ]);
        var kinds = new ItemKindRegistry(types.All);
        var registry = new MetadataProviderRegistry(types);
        StubProvider[] providers =
        [
            new("nfo", [TestKinds.Movie.Value, TestKinds.Show.Value, TestKinds.Season.Value, TestKinds.Episode.Value], [], true),
            new("tmdb", [TestKinds.Movie.Value, TestKinds.Show.Value], ["aired"], true),
            new("offline", [TestKinds.Show.Value, TestKinds.Episode.Value], ["dvd"], false),
            new("books", ["book"], [], true),
        ];
        registry.Freeze([.. providers.Select(p => new MetadataProviderInfo(p.Id, null, p.Kinds, [], [.. p.Orderings.Select(o => o.Name)], false))]);
        return new MetadataSettingsValidator(kinds, registry, new StubProviders(providers));
    }

    private static Library Library(string type, string? settings = null) => new() { Name = "Library", Type = type, Settings = settings ?? "{}" };

    private static JsonObject Json(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Show_libraries_accept_known_orderings_and_pairs()
    {
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Shows),
            new JsonObject { ["EpisodeOrdering"] = "tmdb.aired", ["FileNumbering"] = "tvdb.dvd", ["Language"] = "de-DE" }));
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Shows), new JsonObject { ["EpisodeOrdering"] = "file" }));
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Movies), []));
    }

    [Theory]
    [InlineData("shows", """{"EpisodeOrdering":"tvdb.dvd"}""", ItemErrors.OrderingUnavailable)]
    [InlineData("shows", """{"EpisodeOrdering":5}""", ItemErrors.OrderingUnavailable)]
    [InlineData("shows", """{"FileNumbering":"aired"}""", ItemErrors.SettingInvalid)]
    [InlineData("movies", """{"EpisodeOrdering":"tmdb.aired"}""", ItemErrors.SettingInvalid)]
    [InlineData("movies", """{"FileNumbering":"tvdb.aired"}""", ItemErrors.SettingInvalid)]
    [InlineData("movies", """{"Language":"german"}""", ItemErrors.SettingInvalid)]
    [InlineData("shows", """{"EpisodeOrdering":"offline.dvd","MetadataProviders":["offline","tmdb"]}""", ItemErrors.OrderingUnavailable)]
    [InlineData("shows", """{"EpisodeOrdering":"tmdb.aired","MetadataProviders":["nfo"]}""", ItemErrors.OrderingUnavailable)]
    [InlineData("shows", """{"MetadataProviders":["tmdb","tmdb"]}""", LibrarySettingsErrors.SettingsInvalid)]
    [InlineData("shows", """{"MetadataProviders":["unknown"]}""", LibrarySettingsErrors.SettingsInvalid)]
    [InlineData("shows", """{"MetadataProviders":["books"]}""", LibrarySettingsErrors.SettingsInvalid)]
    [InlineData("shows", """{"MetadataProviders":"tmdb"}""", LibrarySettingsErrors.SettingsInvalid)]
    [InlineData("movies", """{"MetadataProviders":["tmdb",3]}""", LibrarySettingsErrors.SettingsInvalid)]
    public void Invalid_library_settings_have_codes(string type, string json, string code) =>
        Assert.Equal(code, Validator.ValidateLibrarySettings(Library(type), Json(json))?.Code);

    [Fact]
    public void Provider_lists_of_registered_providers_serving_the_type_pass()
    {
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Movies), Json("""{"MetadataProviders":["tmdb","nfo"]}""")));
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Shows), Json("""{"MetadataProviders":[]}""")));
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Shows), Json("""{"MetadataProviders":["offline"]}""")));
    }

    [Fact]
    public void Unchanged_stored_values_pass_even_when_their_provider_is_gone()
    {
        const string Stored = """{"MetadataProviders":["gone","tmdb"],"EpisodeOrdering":"gone.dvd"}""";
        Assert.Null(Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Shows, Stored), Json("""{"MetadataProviders":["gone","tmdb"],"EpisodeOrdering":"gone.dvd","Language":"de-DE"}""")));
        Assert.Equal(LibrarySettingsErrors.SettingsInvalid,
            Validator.ValidateLibrarySettings(Library(LibraryTypeNames.Shows, Stored), Json("""{"MetadataProviders":["tmdb","gone"],"EpisodeOrdering":"gone.dvd"}"""))?.Code);
        Assert.Equal(ItemErrors.OrderingUnavailable,
            Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows, Stored), TestKinds.Show, Json("""{"EpisodeOrdering":"offline.dvd"}"""), Json("""{"EpisodeOrdering":"file"}"""))?.Code);
        Assert.Null(Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows, Stored), TestKinds.Show, Json("""{"EpisodeOrdering":"offline.dvd"}"""), Json("""{"EpisodeOrdering":"offline.dvd"}""")));
    }

    [Fact]
    public void Ordering_per_item_only_on_shows_and_from_the_library_list()
    {
        Assert.Null(Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows), TestKinds.Show, new JsonObject { ["EpisodeOrdering"] = "file" }, null));
        Assert.Null(Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows), TestKinds.Show, new JsonObject { ["EpisodeOrdering"] = "tmdb.aired" }, null));
        Assert.Equal(ItemErrors.SettingInvalid, Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows), TestKinds.Movie, new JsonObject { ["EpisodeOrdering"] = "file" }, null)?.Code);
        Assert.Equal(ItemErrors.OrderingUnavailable, Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows), TestKinds.Show, new JsonObject { ["EpisodeOrdering"] = "x" }, null)?.Code);
        Assert.Equal(ItemErrors.OrderingUnavailable, Validator.ValidateItemSettings(Library(LibraryTypeNames.Shows, """{"MetadataProviders":["nfo"]}"""),
            TestKinds.Show, new JsonObject { ["EpisodeOrdering"] = "tmdb.aired" }, null)?.Code);
    }

    [Fact]
    public void Available_orderings_are_file_and_those_of_active_listed_providers()
    {
        Assert.Equal(["file", "tmdb.aired"], Validator.Available(LibraryTypeNames.Shows, null));
        Assert.Equal(["file"], Validator.Available(LibraryTypeNames.Shows, Json("""{"MetadataProviders":["offline","nfo"]}""")));
    }

    [Fact]
    public void Core_impact_refreshes_on_a_changed_list_and_rematches_on_a_changed_ordering()
    {
        var rules = new CoreSettingsImpactRules();
        Assert.Equal(new CoreSettingsImpact(IdentityImpact.None, true), rules.Of(LibraryTypeNames.Movies, null, Json("""{"MetadataProviders":["tmdb"]}""")));
        Assert.Equal(new CoreSettingsImpact(IdentityImpact.None, false), rules.Of(LibraryTypeNames.Movies, Json("""{"MetadataProviders":["tmdb"],"Language":"de-DE"}"""), Json("""{"MetadataProviders":["tmdb"]}""")));
        Assert.Equal(new CoreSettingsImpact(IdentityImpact.RefreshThenRematch, false), rules.Of("books", null, Json("""{"EpisodeOrdering":"bookdb.volume"}""")));
        Assert.Equal(new CoreSettingsImpact(IdentityImpact.RefreshThenRematch, true), rules.Of(LibraryTypeNames.Shows, Json("""{"EpisodeOrdering":"file"}"""), Json("""{"MetadataProviders":["nfo"]}""")));
    }

    [Fact]
    public void Effective_ordering_prefers_the_show()
    {
        Assert.Equal("tmdb.aired", EpisodeOrderingRules.Effective(null, null, "tmdb.aired"));
        Assert.Equal("file", EpisodeOrderingRules.Effective(new JsonObject { ["EpisodeOrdering"] = "file" }, null, "tmdb.aired"));
        Assert.Equal("tmdb.aired", EpisodeOrderingRules.Effective(new JsonObject { ["EpisodeOrdering"] = "file" }, new JsonObject { ["EpisodeOrdering"] = "tmdb.aired" }, "file"));
    }

    [Fact]
    public void Waiting_refreshes_merge()
    {
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        Assert.Equal([a, b], MetadataRefreshJobParameters.Merge(new([a]), new([b, a])).ItemIds);
        Assert.Null(MetadataRefreshJobParameters.Merge(new([a]), new()).ItemIds);
        Assert.True(MetadataRefreshJobParameters.Merge(new(OrderingChanged: true), new([b])).OrderingChanged);
    }

    [Fact]
    public void Refresh_item_lists_beyond_the_limit_become_a_library_refresh()
    {
        static List<Guid> Ids(int count) => [.. Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7())];
        var half = Ids(Core.Jobs.JobParameterLimits.MaxIds / 2);
        var other = Ids(Core.Jobs.JobParameterLimits.MaxIds / 2);

        Assert.Equal(Core.Jobs.JobParameterLimits.MaxIds, MetadataRefreshJobParameters.Merge(new(half), new(other)).ItemIds!.Count);
        Assert.Null(MetadataRefreshJobParameters.Merge(new(half), new([.. other, Guid.CreateVersion7()])).ItemIds);
        Assert.True(MetadataRefreshJobParameters.Merge(new(half, OrderingChanged: true), new(Ids(Core.Jobs.JobParameterLimits.MaxIds))).OrderingChanged);
        Assert.Equal(half, MetadataRefreshJobParameters.ForItems(half).ItemIds);
        Assert.Null(MetadataRefreshJobParameters.ForItems(Ids(Core.Jobs.JobParameterLimits.MaxIds + 1)).ItemIds);
    }

    [Fact]
    public void Locked_fields_round_trip_and_ignore_garbage()
    {
        Assert.Equal(["title", "year"], LockedFields.Read(LockedFields.Write(["year", "title", "year"])));
        Assert.Empty(LockedFields.Read("not json"));
        Assert.Empty(LockedFields.Read("{\"a\":1}"));
    }

    [Fact]
    public void Show_folder_skips_season_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "shows", "Show (2020)");
        string[] files = [Path.Combine(root, "Season 01", "a.mkv"), Path.Combine(root, "Season 02", "b.mkv"), Path.Combine(root, "Specials", "c.mkv")];

        Assert.Equal(root, LocalFiles.ShowFolder(files));
        Assert.True(LocalFiles.IsSeasonFolder("Staffel 3"));
        Assert.False(LocalFiles.IsSeasonFolder("Show (2020)"));
    }

    private sealed class KindsHandler(string libraryType, IReadOnlyList<string> defaults, IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IReadOnlyList<string> DefaultMetadataProviders => defaults;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }

    private sealed class StubProvider(string id, IReadOnlyList<string> kinds, IReadOnlyList<string> orderings, bool active) : IMetadataProvider
    {
        public string Id => id;

        public IReadOnlyList<string> Kinds => kinds;

        public bool IsActive => active;

        public IReadOnlyList<MetadataOrdering> Orderings { get; } = [.. orderings.Select(o => new MetadataOrdering(o, o))];

        public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

        public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataResult?>(null);
    }

    private sealed class StubProviders(IReadOnlyList<StubProvider> providers) : IMetadataProviders
    {
        public IMetadataProvider? Find(string id) => providers.FirstOrDefault(p => p.Id == id);
    }
}
