using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video.Tests;

/// <summary>
/// Parser-Tabelle (ROADMAP M1, Ausstiegskriterium „≥ 300 reale Namen grün“): <c>tests/fixtures/scanning/parser-table.tsv</c>.
/// Ein Lauf meldet alle abweichenden Zeilen auf einmal.
/// </summary>
public class ParserTableTests
{
    private static readonly string TablePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "parser-table.tsv");

    private static IEnumerable<string[]> Rows() => File.ReadLines(TablePath)
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split('\t'));

    [Fact]
    public void Table_has_at_least_300_names()
    {
        Assert.True(Rows().Count() >= 300, $"Only {Rows().Count()} rows in the parser table.");
    }

    [Fact]
    public void Every_row_of_the_table_parses_as_expected()
    {
        var handlers = new Dictionary<string, ILibraryTypeHandler>(StringComparer.Ordinal)
        {
            [LibraryTypeNames.Movies] = new MoviesHandler(),
            [LibraryTypeNames.Shows] = new ShowsHandler(),
        };
        var failures = new List<string>();
        foreach (var row in Rows())
        {
            Assert.Equal(10, row.Length);
            var (type, path, title, year, season, episode, end, episodeTitle, version, ids) =
                (row[0], row[1], row[2], row[3], row[4], row[5], row[6], row[7], row[8], row[9]);
            var parsed = handlers[type].ParsePath(path);
            var actual = Describe(type, parsed);
            var expected = title == "<none>" ? "<none>" : $"{title}|{year}|{season}|{episode}|{end}|{episodeTitle}|{version}|{ids}";
            if (actual != expected)
                failures.Add($"{type}\t{path}\n    expected {expected}\n    actual   {actual}");
        }
        Assert.True(failures.Count == 0, $"{failures.Count} rows differ:\n" + string.Join('\n', failures));
    }

    [Fact]
    public void Anchor_groups_versions_of_a_movie_and_episodes_of_a_show()
    {
        var movies = new MoviesHandler();
        Assert.Equal(movies.ParsePath("Inception (2010)/Inception (2010).mkv")!.AnchorKey, movies.ParsePath("Inception (2010)/Inception (2010) - 4K.mkv")!.AnchorKey);
        Assert.NotEqual(movies.ParsePath("Action/Heat (1995).mkv")!.AnchorKey, movies.ParsePath("Action/Alien (1979).mkv")!.AnchorKey);
        Assert.Equal(movies.ParsePath("Heat (1995).mkv")!.AnchorKey, movies.ParsePath("Heat (1995) - 4K.mkv")!.AnchorKey);

        var shows = new ShowsHandler();
        Assert.Equal("Dark (2017)", shows.ParsePath("Dark (2017)/Season 01/Dark - S01E01.mkv")!.AnchorKey);
        Assert.Equal("Dark (2017)", shows.ParsePath("Dark (2017)/Season 02/Dark.S02E01.1080p.WEB.h264-GRP/dark.s02e01.mkv")!.AnchorKey);
        Assert.Equal(shows.ParsePath("Dark.S01E01.720p.HDTV.x264-GRP.mkv")!.AnchorKey, shows.ParsePath("Dark.S03E08.1080p.WEB.x264-GRP.mkv")!.AnchorKey);
    }

    private static string Describe(string type, ParsedMediaPath? parsed)
    {
        if (parsed is null)
            return "<none>";
        var top = parsed.Hierarchy[0];
        var leaf = parsed.Hierarchy[^1];
        var ids = top.ExternalIds is null ? string.Empty
            : string.Join(',', top.ExternalIds.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        if (type == LibraryTypeNames.Movies)
        {
            Assert.Single(parsed.Hierarchy);
            Assert.Equal(ItemKind.Movie, top.Kind);
            return $"{top.Title}|{N(top.Year)}|||||{parsed.VersionName}|{ids}";
        }
        Assert.Equal([ItemKind.Show, ItemKind.Season, ItemKind.Episode], parsed.Hierarchy.Select(h => h.Kind));
        Assert.Equal(leaf.ParentIndexNumber, parsed.Hierarchy[1].IndexNumber);
        var end = leaf.Extra is not null && leaf.Extra.TryGetValue(ShowsHandler.IndexNumberEnd, out var e) ? N(e) : string.Empty;
        return $"{top.Title}|{N(top.Year)}|{N(leaf.ParentIndexNumber)}|{N(leaf.IndexNumber)}|{end}|{leaf.Title}|{parsed.VersionName}|{ids}";
    }

    private static string N(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}
