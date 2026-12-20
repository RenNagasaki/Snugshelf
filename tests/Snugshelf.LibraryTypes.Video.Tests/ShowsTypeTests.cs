using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.LibraryTypes.Video.Tests;

/// <summary>D48: which setting affects the identity is decided by the library type.</summary>
public class ShowsTypeTests
{
    private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Episode_ordering_needs_refresh_file_numbering_only_rematch()
    {
        var handler = new ShowsType();
        var before = Settings("""{"EpisodeOrdering":"tvdb.aired","FileNumbering":"tvdb.aired"}""");

        Assert.Equal(SettingsImpact.None, handler.LibrarySettingsImpact(before, Settings("""{"EpisodeOrdering":"tvdb.aired","FileNumbering":"tvdb.aired"}""")));
        Assert.Equal(SettingsImpact.Rematch, handler.LibrarySettingsImpact(before, Settings("""{"EpisodeOrdering":"tvdb.aired","FileNumbering":"tvdb.dvd"}""")));
        Assert.Equal(SettingsImpact.RefreshThenRematch, handler.LibrarySettingsImpact(before, Settings("""{"EpisodeOrdering":"tmdb.aired","FileNumbering":"tvdb.dvd"}""")));
        Assert.Equal(SettingsImpact.RefreshThenRematch, handler.ItemSettingsImpact(null, Settings("""{"EpisodeOrdering":"tmdb.aired"}""")));
        Assert.Equal(SettingsImpact.None, new MoviesType().LibrarySettingsImpact(null, before));
    }
}
