using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Tests;

public sealed class MetadataSettingsTests
{
    private static readonly MetadataSettingsValidator Validator = new(new ItemKindRegistry([
        new KindsHandler(LibraryTypeNames.Movies, [new(TestKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Progress | ItemKindFlags.Listed, ContentKind.Movie)]),
        new KindsHandler(LibraryTypeNames.Shows,
        [
            new(TestKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series),
            new(TestKinds.Season, ItemKindRole.SeriesGroup, ItemKindFlags.Listed, null),
            new(TestKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Progress | ItemKindFlags.Listed, null),
        ]),
    ]));

    [Fact]
    public void Show_libraries_accept_known_orderings_and_pairs()
    {
        Assert.Null(Validator.ValidateLibrarySettings(LibraryTypeNames.Shows,
            new JsonObject { ["EpisodeOrdering"] = "tmdb.aired", ["FileNumbering"] = "tvdb.dvd", ["Language"] = "de-DE" }));
        Assert.Null(Validator.ValidateLibrarySettings(LibraryTypeNames.Shows, new JsonObject { ["EpisodeOrdering"] = "file" }));
        Assert.Null(Validator.ValidateLibrarySettings(LibraryTypeNames.Movies, []));
    }

    [Theory]
    [InlineData("shows", """{"EpisodeOrdering":"tvdb.dvd"}""", ItemErrors.OrderingUnavailable)]
    [InlineData("shows", """{"EpisodeOrdering":5}""", ItemErrors.OrderingUnavailable)]
    [InlineData("shows", """{"FileNumbering":"aired"}""", ItemErrors.SettingInvalid)]
    [InlineData("movies", """{"EpisodeOrdering":"tmdb.aired"}""", ItemErrors.SettingInvalid)]
    [InlineData("movies", """{"FileNumbering":"tvdb.aired"}""", ItemErrors.SettingInvalid)]
    [InlineData("movies", """{"Language":"german"}""", ItemErrors.SettingInvalid)]
    public void Invalid_library_settings_have_codes(string type, string json, string code) =>
        Assert.Equal(code, Validator.ValidateLibrarySettings(type, (JsonObject)JsonNode.Parse(json)!)?.Code);

    [Fact]
    public void Ordering_per_item_only_on_shows()
    {
        Assert.Null(Validator.ValidateItemSettings(TestKinds.Show, new JsonObject { ["EpisodeOrdering"] = "file" }));
        Assert.Equal(ItemErrors.SettingInvalid, Validator.ValidateItemSettings(TestKinds.Movie, new JsonObject { ["EpisodeOrdering"] = "file" })?.Code);
        Assert.Equal(ItemErrors.OrderingUnavailable, Validator.ValidateItemSettings(TestKinds.Show, new JsonObject { ["EpisodeOrdering"] = "x" })?.Code);
    }

    [Fact]
    public void Effective_ordering_prefers_the_show()
    {
        Assert.Equal("tmdb.aired", EpisodeOrderings.Effective(null, null));
        Assert.Equal("file", EpisodeOrderings.Effective(new JsonObject { ["EpisodeOrdering"] = "file" }, null));
        Assert.Equal("tmdb.aired", EpisodeOrderings.Effective(new JsonObject { ["EpisodeOrdering"] = "file" }, new JsonObject { ["EpisodeOrdering"] = "tmdb.aired" }));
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

    /// <summary>The video kinds the validator sees in the host, without referencing the video module.</summary>
    private sealed class KindsHandler(string libraryType, IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => libraryType;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }
}
