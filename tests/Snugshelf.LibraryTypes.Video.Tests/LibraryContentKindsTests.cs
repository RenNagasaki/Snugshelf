using System.Text.Json.Nodes;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video.Tests;

/// <summary>
/// The content kind of the video library types (work package scope 3): the single content kind of the top-level kinds,
/// none for clips and YouTube, and the *arr kind derived from it for <c>LibraryView.arrKind</c>.
/// </summary>
public sealed class LibraryContentKindsTests
{
    private static readonly ILibraryTypeHandler[] Handlers = [new ClipsHandler(), new MoviesHandler(), new ShowsHandler(), new YouTubeHandler()];

    [Fact]
    public void Movies_give_movie_shows_give_series_and_clips_and_youtube_give_none()
    {
        Assert.Equal(ContentKind.Movie, LibraryContentKinds.Of(new MoviesHandler()));
        Assert.Equal(ContentKind.Series, LibraryContentKinds.Of(new ShowsHandler()));
        Assert.Null(LibraryContentKinds.Of(new ClipsHandler()));
        Assert.Null(LibraryContentKinds.Of(new YouTubeHandler()));
    }

    [Fact]
    public void The_map_over_all_handlers_gives_each_library_type_its_content_kind_and_arr_kind()
    {
        var map = LibraryContentKinds.Map(Handlers);

        Assert.Equal(
            [
                (LibraryTypeNames.Clips, (ContentKind?)null, (ArrKind?)null),
                (LibraryTypeNames.Movies, ContentKind.Movie, ArrKind.Radarr),
                (LibraryTypeNames.Shows, ContentKind.Series, ArrKind.Sonarr),
                (LibraryTypeNames.YouTube, null, null),
            ],
            map.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (e.Key, e.Value, ArrKinds.ForContent(e.Value))));
    }

    [Fact]
    public void A_type_whose_top_level_kinds_name_two_content_kinds_or_none_gives_no_content_kind()
    {
        var mixed = new FakeHandler("mixed",
        [
            new ItemKindDescriptor(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Listed, ContentKind.Movie),
            new ItemKindDescriptor(VideoKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, ContentKind.Series),
        ]);
        var nested = new FakeHandler("nested",
        [
            new ItemKindDescriptor(VideoKinds.Show, ItemKindRole.Series, ItemKindFlags.Listed, null),
            new ItemKindDescriptor(VideoKinds.Episode, ItemKindRole.SeriesEntry, ItemKindFlags.Listed, ContentKind.Series),
        ]);
        var twice = new FakeHandler("twice",
        [
            new ItemKindDescriptor(VideoKinds.Movie, ItemKindRole.Standalone, ItemKindFlags.Listed, ContentKind.Movie),
            new ItemKindDescriptor(VideoKinds.Clip, ItemKindRole.Standalone, ItemKindFlags.Listed, ContentKind.Movie),
        ]);

        Assert.Null(LibraryContentKinds.Of(mixed));
        Assert.Null(LibraryContentKinds.Of(nested));
        Assert.Equal(ContentKind.Movie, LibraryContentKinds.Of(twice));
    }

    private sealed class FakeHandler(string type, IReadOnlyList<ItemKindDescriptor> kinds) : ILibraryTypeHandler
    {
        public string LibraryType => type;

        public IReadOnlyList<ItemKindDescriptor> Kinds => kinds;

        public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

        public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

        public ParsedMediaPath? ParsePath(string relativePath) => null;
    }
}
