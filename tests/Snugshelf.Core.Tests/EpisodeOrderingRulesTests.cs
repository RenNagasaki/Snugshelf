using System.Text.Json.Nodes;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Tests;

/// <summary>Episodenordnung und Nummerierung der Dateien (D48, D93), gemeinsam für Metadaten und Import.</summary>
public sealed class EpisodeOrderingRulesTests
{
    [Fact]
    public void File_numbering_defaults_to_tvdb_aired()
    {
        Assert.Equal("tvdb.aired", EpisodeOrderingRules.FileNumberingOf(null));
        Assert.Equal("tvdb.dvd", EpisodeOrderingRules.FileNumberingOf(new JsonObject { ["FileNumbering"] = "tvdb.dvd" }));
    }

    [Theory]
    [InlineData("tmdb.aired", "tvdb.aired", "tmdb.aired")]
    [InlineData("file", "tvdb.aired", "tvdb.aired")]
    [InlineData("file", "tvdb.dvd", "tvdb.dvd")]
    public void Ids_follow_the_effective_ordering_or_the_file_numbering(string effective, string fileNumbering, string expected) =>
        Assert.Equal(expected, EpisodeOrderingRules.IdsFollow(effective, fileNumbering));

    [Theory]
    [InlineData("file", "tvdb.aired", true)]
    [InlineData("tvdb.aired", "tvdb.aired", true)]
    [InlineData("tvdb.dvd", "tvdb.aired", false)]
    [InlineData("tmdb.aired", "tvdb.aired", false)]
    public void Source_numbers_compare_as_file_or_as_the_file_numbering(string numbering, string fileNumbering, bool expected) =>
        Assert.Equal(expected, EpisodeOrderingRules.NumbersComparable(numbering, fileNumbering));

    [Theory]
    [InlineData("tmdb.aired", "tmdb")]
    [InlineData("tvdb.absolute", "tvdb")]
    [InlineData("file", null)]
    [InlineData("nodot", null)]
    [InlineData("my.prov.aired", "my.prov")]
    [InlineData("a.b.c.volume", "a.b.c")]
    public void Provider_of_a_pair(string pair, string? expected) =>
        Assert.Equal(expected, EpisodeOrderingRules.ProviderOf(pair));

    [Theory]
    [InlineData("tmdb.aired", "aired")]
    [InlineData("my.prov.volume", "volume")]
    [InlineData("file", null)]
    [InlineData("nodot", null)]
    [InlineData("trailing.", null)]
    public void Name_of_a_pair(string pair, string? expected) =>
        Assert.Equal(expected, EpisodeOrderingRules.NameOf(pair));

    [Fact]
    public void The_default_ordering_applies_only_without_a_series_or_library_value()
    {
        var library = new JsonObject { ["EpisodeOrdering"] = "tvdb.dvd" };
        var show = new JsonObject { ["EpisodeOrdering"] = "file" };

        Assert.Equal(
            ("bookdb.volume", "tvdb.dvd", "file", "bookdb.volume"),
            (EpisodeOrderingRules.Effective(null, null, "bookdb.volume"), EpisodeOrderingRules.Effective(library, null, "bookdb.volume"),
                EpisodeOrderingRules.Effective(library, show, "bookdb.volume"),
                EpisodeOrderingRules.Effective(new JsonObject { ["EpisodeOrdering"] = 5 }, null, "bookdb.volume")));
        Assert.Throws<ArgumentException>(() => EpisodeOrderingRules.Effective(null, null, ""));
    }
}
