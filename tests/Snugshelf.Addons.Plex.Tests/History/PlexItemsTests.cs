using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.HistoryKit;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>
/// The library query against recorded answers (IMPORT "Preliminary findings"): keys of D91, external ids, paths,
/// <c>AddedAtReliable</c> (D92), episodes with the numbers of the file and the ordering of <c>SeasonType</c> (D93).
/// </summary>
public sealed class PlexItemsTests
{
    private static readonly ImportConnection Connection = new(PlexFakeServer.Url, "item-test-token");

    /// <summary><c>createdAt</c> of the library for the real answer: items before it carry the file time.</summary>
    private static readonly DateTimeOffset Created = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

    private static readonly ImportLibrary Movies = new("1", "Movies", ImportItemKinds.Movie, Created);

    private static readonly ImportLibrary Shows = new("2", "Shows", ImportItemKinds.Show, Created);

    private static PlexFakeServer ShowServer(string allLeaves, Func<string, string?>? showOrdering = null)
    {
        var server = new PlexFakeServer();
        server.On("library/sections/2/prefs", PlexFakeServer.Fixture("episode-ordering", "section-prefs.json"));
        server.On("library/sections/2/allLeaves", allLeaves);
        server.On(r => r.Path.StartsWith("library/metadata/", StringComparison.Ordinal) && r.Query.ContainsKey("includePreferences")
            ? new PlexResponse(System.Net.HttpStatusCode.OK, Show(r.Path["library/metadata/".Length..], showOrdering?.Invoke(r.Path["library/metadata/".Length..]) ?? ""))
            : null);
        return server;
    }

    /// <summary>The answer for a show (<c>firefly-show-preferences.json</c>) with its own <paramref name="ordering"/>.</summary>
    private static string Show(string ratingKey, string ordering)
    {
        var root = JsonNode.Parse(PlexFakeServer.Fixture("episode-ordering", "firefly-show-preferences.json"))!;
        var show = root["MediaContainer"]!["Metadata"]![0]!;
        show["ratingKey"] = ratingKey;
        show["showOrdering"] = ordering;
        foreach (var setting in show["Preferences"]!["Setting"]!.AsArray())
        {
            if ((string?)setting!["id"] == "showOrdering")
                setting["value"] = ordering;
        }
        return root.ToJsonString();
    }

    [Fact]
    public async Task Movies_of_the_real_answer_give_keys_ids_paths_and_the_added_at_rule()
    {
        var server = new PlexFakeServer();
        server.On("library/sections/1/all", PlexFakeServer.Fixture("real-anonymized", "linux-movies-owner.json"));

        var items = await Source(server).GetItemsAsync(Connection, Movies, Ct).ToListAsync();

        Assert.Equal(14, items.Count);
        Assert.All(items, i => Assert.Equal((ImportItemKinds.Movie, "1", (ImportEpisode?)null), (i.Kind, i.LibraryKey, i.Episode)));
        var first = items.Single(i => i.Key == "1:plex://1000000");
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "1000001", ["tmdb"] = "1000002", ["tvdb"] = "1000003" }, first.ExternalIds);
        Assert.Equal("/data/movies/2 Basalt89 2 Distel51 (2003)/2 Basalt89 2 Distel51 (2003).mkv", first.Path);
        Assert.Equal("movie Leuchtturm", first.Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1477291760), first.AddedAt);
        // addedAt before createdAt of the library is the file time of the first scan (D92).
        Assert.False(first.AddedAtReliable);
        Assert.True(items.Single(i => i.Key == "1:plex://1000004").AddedAtReliable);
        Assert.Equal(items.Count, items.Select(i => i.Key).Distinct().Count());
        // The token only as a header, never in the URL (review M-8); paging through the container headers.
        Assert.All(server.Requests, r => Assert.Equal(("item-test-token", false), (r.Token, r.Uri.ToString().Contains("token", StringComparison.OrdinalIgnoreCase))));
        Assert.All(server.Requests, r => Assert.Equal((0, 500), (r.Start, r.Size)));
        Assert.Equal("application/json", server.Requests.First().Accept);
    }

    [Fact]
    public async Task Episodes_of_the_real_answer_follow_the_file_numbers_with_local_guids_as_rating_keys()
    {
        var server = ShowServer(PlexFakeServer.Fixture("real-anonymized", "linux-episodes-owner.json"), show => show == "47787" ? "tvdbDvd" : "");

        var items = await Source(server).GetItemsAsync(Connection, Shows, Ct).ToListAsync();

        Assert.Equal(20, items.Count);
        Assert.All(items, i => Assert.Equal((ImportItemKinds.Episode, "file"), (i.Kind, i.Episode?.Numbering)));
        // local:// gives rk:<ratingKey> (D91).
        Assert.Equal(["rk:5108", "rk:5109"], items.Where(i => i.Key.StartsWith("rk:", StringComparison.Ordinal)).Select(i => i.Key));
        var special = items.Single(i => i.Key == "2:plex://1000091");
        Assert.Equal((0, 159), (special.Episode!.Season, special.Episode.Episode));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "1000092" }, special.ExternalIds);
        // The library is "aired" (section-prefs), a show's own ordering wins.
        Assert.Equal("tvdb.aired", special.Episode.Ordering);
        Assert.Equal("tvdb.dvd", items.Single(i => i.Key == "2:plex://1000119").Episode!.Ordering);
        Assert.Equal("78874", special.Episode.ShowExternalIds["tvdb"]);
        // One request per show.
        Assert.Equal(8, server.Requests.Count(r => r.Query.ContainsKey("includePreferences")));
    }

    [Fact]
    public async Task Double_episodes_come_as_two_items_on_the_same_file()
    {
        var server = ShowServer(PlexFakeServer.Fixture("real-anonymized", "linux-episodes-owner.json"));

        var items = await Source(server).GetItemsAsync(Connection, Shows, Ct).ToListAsync();

        // S01E23-E24: Plex puts two episodes on one file (D97).
        var pair = items.Where(i => i.Path?.EndsWith("S01E23-Nebel.mkv", StringComparison.Ordinal) == true).ToList();
        Assert.Equal([23, 24], pair.Select(i => i.Episode!.Episode).Order());
        Assert.Equal(2, pair.Select(i => i.Key).Distinct().Count());
    }

    public static TheoryData<string, string, string?, string> Orderings => new()
    {
        // File S01E01 (ratingKey 3): another episode with its own id per ordering (IMPORT "Episode ordering").
        { "firefly-allLeaves-tmdbAiring.json", "tmdbAiring", "tmdb.aired", "tt0579539" },
        { "firefly-allLeaves-tvdbAiring.json", "tvdbAiring", "tvdb.aired", "tt0579539" },
        { "firefly-allLeaves-tvdbDvd.json", "tvdbDvd", "tvdb.dvd", "tt0579535" },
        { "firefly-allLeaves-tvdbAbsolute.json", "tvdbAbsolute", "tvdb.absolute", "tt0579535" },
        // "" is the ordering of the library (section-prefs: aired), one that cannot be mapped gives null (D93).
        { "firefly-allLeaves-tvdbAiring.json", "", "tvdb.aired", "tt0579539" },
        { "firefly-allLeaves-tmdbAiring.json", "tmdbGroup-5acfb484c3a368738a004068", null, "tt0579539" },
    };

    [Theory]
    [MemberData(nameof(Orderings))]
    public async Task Firefly_orderings_map_to_the_pair_and_keep_the_file_numbers(string fixture, string seasonType, string? ordering, string imdb)
    {
        var server = ShowServer(PlexFakeServer.Fixture("episode-ordering", fixture), _ => seasonType);

        var items = await Source(server).GetItemsAsync(Connection, Shows, Ct).ToListAsync();

        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal(("file", ordering), (i.Episode!.Numbering, i.Episode.Ordering)));
        var first = items.Single(i => i.Path!.EndsWith("S01E01.mkv", StringComparison.Ordinal));
        Assert.Equal((1, 1), (first.Episode!.Season, first.Episode.Episode));
        Assert.Equal(imdb, first.ExternalIds["imdb"]);
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "tt0303461", ["tmdb"] = "1437", ["tvdb"] = "78874" }, first.Episode.ShowExternalIds);
    }

    [Fact]
    public void Unknown_season_types_give_no_ordering()
    {
        Assert.Null(PlexMapping.Ordering("tmdbGroup-6463b4890f3655011907aac2"));
        Assert.Null(PlexMapping.Ordering(null));
        Assert.Equal("tvdb.aired", PlexMapping.Ordering("aired"));
    }

    public static TheoryData<string, string, string> Platforms => new()
    {
        { "linux", "Linux", "posix" },
        { "synology", "Linux", "posix" },
        { "windows", "Windows", "windows" },
        { "macos", "MacOSX", "macos" },
    };

    [Theory]
    [MemberData(nameof(Platforms))]
    public async Task Platform_comes_from_the_root_and_paths_hit_the_locations(string fixture, string platform, string expected)
    {
        var root = JsonNode.Parse(PlexFakeServer.Fixture("paths", fixture + ".json"))!["MediaContainer"]!;
        var server = new PlexFakeServer();
        server.On("identity", PlexFakeServer.Fixture("fresh-servers", "b-identity.json"));
        server.On("", new JsonObject { ["MediaContainer"] = new JsonObject { ["platform"] = platform } }.ToJsonString());
        server.On("library/sections", new JsonObject { ["MediaContainer"] = new JsonObject { ["Directory"] = root["Directory"]!.DeepClone() } }.ToJsonString());
        foreach (var directory in root["Directory"]!.AsArray())
        {
            var key = (string)directory!["key"]!;
            var show = (string?)directory["type"] == "show";
            var metadata = new JsonArray([.. root["Metadata"]!.AsArray().Where(m => (string?)m!["type"] == (show ? "episode" : "movie")).Select(m => m!.DeepClone())]);
            server.On($"library/sections/{key}/{(show ? "allLeaves" : "all")}", new JsonObject { ["MediaContainer"] = new JsonObject { ["Metadata"] = metadata } }.ToJsonString());
            server.On($"library/sections/{key}/prefs", PlexFakeServer.Fixture("episode-ordering", "section-prefs.json"));
        }
        var source = Source(server);

        var info = await source.TestAsync(Connection, Ct);

        Assert.Equal((expected, "999de994667db59db4cfe150737d4510ee557eb8"), (info.Platform, info.SourceInstanceKey));
        Assert.Equal(root["Directory"]!.AsArray().Select(d => (string)d!["key"]!), info.Libraries.Select(l => l.Key));
        var separator = expected == "windows" ? '\\' : '/';
        var comparison = expected == "posix" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var library in info.Libraries)
        {
            var locations = root["Directory"]!.AsArray().Where(d => (string?)d!["key"] == library.Key)
                .SelectMany(d => d!["Location"]!.AsArray()).Select(l => ((string)l!["path"]!).TrimEnd(separator) + separator).ToList();
            var items = await source.GetItemsAsync(Connection, library, Ct).ToListAsync();
            Assert.Equal(root["Metadata"]!.AsArray().Count(m => (string?)m!["type"] == (library.Kind == ImportItemKinds.Show ? "episode" : "movie")), items.Count);
            Assert.All(items, i => Assert.Contains(locations, l => i.Path!.StartsWith(l, comparison)));
        }
    }

    [Fact]
    public async Task Test_reads_the_instance_libraries_and_created_at()
    {
        var scenario = new PlexScenario();

        var info = await Source(scenario.Server).TestAsync(scenario.ContractConnection, Ct);

        Assert.Equal((PlexScenario.MachineIdentifier, "1.43.5.11079-b3b13e506", "posix"), (info.SourceInstanceKey, info.Version, info.Platform));
        Assert.Equal(["1", "2", "3", "6"], info.Libraries.Select(l => l.Key));
        Assert.Equal([ImportItemKinds.Movie, ImportItemKinds.Show, ImportItemKinds.Show, ImportItemKinds.Show], info.Libraries.Select(l => l.Kind));
        Assert.All(info.Libraries, l => Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_600_000_000), l.CreatedAt));
        Assert.Equal(["identity", "", "library/sections"], scenario.Server.Requests.Select(r => r.Path));
    }

    public static TheoryData<string, string, bool> Instances => new()
    {
        // A DB restore and a move with the data folder keep the key, a new installation gets another (D46).
        { "a-identity-after-db-restore.json", "c-identity-after-move.json", true },
        { "a-identity-after-db-restore.json", "d-identity-fresh-install-with-db-of-a.json", false },
        { "a-identity-after-db-restore.json", "b-identity.json", false },
    };

    [Theory]
    [MemberData(nameof(Instances))]
    public async Task Instance_key_survives_restore_and_move_but_not_a_new_install(string before, string after, bool same)
    {
        async Task<string> KeyAsync(string identity)
        {
            var server = new PlexFakeServer();
            server.On("identity", PlexFakeServer.Fixture("fresh-servers", identity));
            server.On("", """{"MediaContainer":{"platform":"Linux"}}""");
            server.On("library/sections", """{"MediaContainer":{"Directory":[]}}""");
            return (await Source(server).TestAsync(Connection, Ct)).SourceInstanceKey;
        }

        Assert.Equal(same, await KeyAsync(before) == await KeyAsync(after));
    }

    [Fact]
    public async Task Unauthorized_and_unreachable_servers_give_their_reasons()
    {
        var scenario = new PlexScenario();
        var wrong = new ImportConnection(PlexFakeServer.Url, "not-a-token");

        var unauthorized = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => Source(scenario.Server).TestAsync(wrong, Ct));
        scenario.Server.ServerDown = true;
        var unreachable = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => Source(scenario.Server).TestAsync(scenario.ContractConnection, Ct));

        Assert.Equal((ImportFailureReason.Unauthorized, ImportFailureReason.Unreachable), (unauthorized.Reason, unreachable.Reason));
        Assert.DoesNotContain("not-a-token", unauthorized.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pages_are_read_until_the_last_short_page()
    {
        var server = new PlexFakeServer();
        server.On("library/sections/1/all", PlexFakeServer.Fixture("real-anonymized", "linux-movies-owner.json"));

        var items = await Source(server, pageSize: 5).GetItemsAsync(Connection, Movies, Ct).ToListAsync();

        Assert.Equal(14, items.Count);
        Assert.Equal([0, 5, 10], server.Requests.Select(r => r.Start!.Value));
    }
}
