using System.Text.Json.Nodes;
using Snugshelf.Core.Libraries;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.LibraryTypes.Video.Tests;

/// <summary>D48: welche Einstellung die Identität betrifft, entscheidet der Typ-Handler.</summary>
public class ShowsHandlerTests
{
    private static JsonObject Settings(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Episode_ordering_needs_refresh_file_numbering_only_rematch()
    {
        var handler = new ShowsHandler();
        var before = Settings("""{"EpisodeOrdering":"tvdb.aired","FileNumbering":"tvdb.aired"}""");

        Assert.Equal(IdentityImpact.None, handler.SettingsAffectIdentity(before, Settings("""{"EpisodeOrdering":"tvdb.aired","FileNumbering":"tvdb.aired"}""")));
        Assert.Equal(IdentityImpact.Rematch, handler.SettingsAffectIdentity(before, Settings("""{"EpisodeOrdering":"tvdb.aired","FileNumbering":"tvdb.dvd"}""")));
        Assert.Equal(IdentityImpact.RefreshThenRematch, handler.SettingsAffectIdentity(before, Settings("""{"EpisodeOrdering":"tmdb.aired","FileNumbering":"tvdb.dvd"}""")));
        Assert.Equal(IdentityImpact.RefreshThenRematch, handler.ItemSettingsAffectIdentity(null, Settings("""{"EpisodeOrdering":"tmdb.aired"}""")));
        Assert.Equal(IdentityImpact.None, new MoviesHandler().SettingsAffectIdentity(null, before));
    }
}
