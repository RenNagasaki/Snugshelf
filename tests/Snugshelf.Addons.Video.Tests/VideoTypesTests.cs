using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;

namespace Snugshelf.Addons.Video.Tests;

/// <summary>The video library types register the kinds of D165 with their engines (D168 (2)) through the contract.</summary>
public sealed class VideoTypesTests
{
    [Fact]
    public void Each_type_registers_its_kinds()
    {
        Assert.Equal([new KindDescriptor("movie", KindRole.Standalone, KindFlags.Progress | KindFlags.Listed, KindContent.Movie, Engines.VideoPlayer)],
            new MoviesType().Kinds);
        Assert.Equal(
        [
            new KindDescriptor("show", KindRole.Series, KindFlags.Listed, KindContent.Series),
            new KindDescriptor("season", KindRole.SeriesGroup, KindFlags.Listed),
            new KindDescriptor("episode", KindRole.SeriesEntry, KindFlags.Progress | KindFlags.Listed, engine: Engines.VideoPlayer),
        ], new ShowsType().Kinds);
        Assert.Equal([new KindDescriptor("clip", KindRole.Standalone, KindFlags.FillerCapable, engine: Engines.VideoPlayer)], new ClipsType().Kinds);
    }

    [Fact]
    public void Names_and_capabilities_of_the_types()
    {
        ILibraryType[] types = [new ClipsType(), new MoviesType(), new ShowsType()];

        Assert.Equal(
            [(VideoTypeNames.Clips, true, true), (VideoTypeNames.Movies, true, true), (VideoTypeNames.Shows, true, true)],
            types.Select(t => (t.Name, t.HasFolders, t.HasItems)));
    }

    [Fact]
    public void Movies_and_shows_default_to_nfo_before_tmdb_and_clips_to_none()
    {
        Assert.Equal(["nfo", "tmdb"], ((ILibraryType)new MoviesType()).DefaultMetadataProviders);
        Assert.Equal(["nfo", "tmdb"], ((ILibraryType)new ShowsType()).DefaultMetadataProviders);
        Assert.Empty(((ILibraryType)new ClipsType()).DefaultMetadataProviders);
    }

    [Theory]
    [InlineData("""{"DefaultAgeRating":16,"Anime":1}""", "DefaultAgeRating", "DefaultAgeRating is a setting of clips libraries.")]
    [InlineData("""{"Anime":1}""", "Anime", "Anime '1' is not true or false.")]
    public void A_type_reports_the_first_problem_with_the_core_code(string settings, string field, string detail) =>
        Assert.Equal(new SettingsProblem("item.setting_invalid", field, detail),
            new MoviesType().ValidateLibrarySettings(JsonNode.Parse(settings)!.AsObject()));

    [Fact]
    public void A_clips_library_names_the_stages_and_refuses_the_anime_switch()
    {
        Assert.Equal(new SettingsProblem("item.setting_invalid", "DefaultAgeRating", "DefaultAgeRating '7' is not one of 0, 6, 12, 16, 18."),
            new ClipsType().ValidateLibrarySettings(new JsonObject { ["DefaultAgeRating"] = 7 }));
        Assert.Equal(new SettingsProblem("item.setting_invalid", "Anime", "Anime is a setting of movie and show libraries."),
            new ClipsType().ValidateLibrarySettings(new JsonObject { ["Anime"] = true }));
    }
}
