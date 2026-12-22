using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Libraries;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Plex;
using static Snugshelf.Import.Registries.ImportSourceMapping;
using static Snugshelf.Import.Tests.Plex.PlexTestKit;
using ImportItemKinds = Snugshelf.Addons.Abstractions.Imports.ImportItemKinds;

namespace Snugshelf.Import.Tests.Plex;

/// <summary>
/// Bibliotheksabfrage gegen die aufgezeichneten Antworten (IMPORT „Vorab-Ermittlung“): Schlüssel nach D91, externe IDs,
/// Pfade, <c>AddedAtReliable</c> (D92), Episoden mit <c>Numbering = file</c> und <c>Ordering</c> aus <c>SeasonType</c> (D93).
/// </summary>
public class PlexItemsTests
{
    private static readonly ImportConnection Connection = new(PlexFakeServer.Url, "item-test-token");

    /// <summary><c>createdAt</c> der Bibliothek für die echte Antwort: Items davor stammen aus der Dateizeit.</summary>
    private static readonly DateTimeOffset Created = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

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

    /// <summary>Antwort einer Serie (<c>firefly-show-preferences.json</c>) mit der eigenen Ordnung <paramref name="ordering"/>.</summary>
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
        var library = new ImportLibrary("1", "Filme", ImportItemKinds.Movie, Created);

        var items = await Source(server).GetItemsAsync(Connection, library, Ct).ToListAsync();

        Assert.Equal(14, items.Count);
        Assert.All(items, i => Assert.Equal((ImportItemKinds.Movie, "1", (ImportEpisode?)null), (i.Kind, i.LibraryKey, i.Episode)));
        var first = items.Single(i => i.Key == "1:plex://1000000");
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "1000001", ["tmdb"] = "1000002", ["tvdb"] = "1000003" }, first.ExternalIds);
        Assert.Equal("/data/movies/2 Basalt89 2 Distel51 (2003)/2 Basalt89 2 Distel51 (2003).mkv", first.Path);
        Assert.Equal("movie Leuchtturm", first.Title);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1477291760), first.AddedAt);
        // addedAt vor createdAt der Bibliothek = Dateizeit des ersten Scans (D92).
        Assert.False(first.AddedAtReliable);
        Assert.True(items.Single(i => i.Key == "1:plex://1000004").AddedAtReliable);
        Assert.Equal(items.Count, items.Select(i => i.Key).Distinct().Count());
        // Token nur als Header, nie in der URL (Review M-8); Paginierung über die Container-Header.
        Assert.All(server.Requests, r => Assert.Equal(("item-test-token", false), (r.Token, r.Uri.ToString().Contains("token", StringComparison.OrdinalIgnoreCase))));
        Assert.All(server.Requests, r => Assert.Equal((0, 500), (r.Start, r.Size)));
        Assert.Contains("application/json", server.Requests.First().Accept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Episodes_of_the_real_answer_follow_the_file_numbers_with_local_guids_as_rating_keys()
    {
        var server = ShowServer(PlexFakeServer.Fixture("real-anonymized", "linux-episodes-owner.json"), show => show == "47787" ? "tvdbDvd" : "");
        var library = new ImportLibrary("2", "Serien", ImportItemKinds.Show, Created);

        var items = await Source(server).GetItemsAsync(Connection, library, Ct).ToListAsync();

        Assert.Equal(20, items.Count);
        Assert.All(items, i =>
        {
            Assert.Equal(ImportItemKinds.Episode, i.Kind);
            Assert.NotNull(i.Episode);
            Assert.Equal(EpisodeOrderingRules.File, i.Episode.Numbering);
        });
        // local:// → rk:<ratingKey> (D91).
        Assert.Equal(["rk:5108", "rk:5109"], items.Where(i => i.Key.StartsWith("rk:", StringComparison.Ordinal)).Select(i => i.Key));
        var special = items.Single(i => i.Key == "2:plex://1000091");
        Assert.Equal((0, 159), (special.Episode!.Season, special.Episode.Episode));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "1000092" }, special.ExternalIds);
        // Bibliothek „aired“ (section-prefs) → tvdb.aired, eigene Ordnung der Serie gewinnt.
        Assert.Equal("tvdb.aired", special.Episode.Ordering);
        Assert.Equal("tvdb.dvd", items.Single(i => i.Key == "2:plex://1000119").Episode!.Ordering);
        Assert.Equal("78874", special.Episode.ShowExternalIds["tvdb"]);
        // Je Serie eine Abfrage der Ordnung.
        Assert.Equal(8, server.Requests.Count(r => r.Query.ContainsKey("includePreferences")));
    }

    [Fact]
    public async Task Double_episodes_come_as_two_items_on_the_same_file()
    {
        var server = ShowServer(PlexFakeServer.Fixture("real-anonymized", "linux-episodes-owner.json"));

        var items = await Source(server).GetItemsAsync(Connection, new ImportLibrary("2", "Serien", ImportItemKinds.Show, Created), Ct).ToListAsync();

        // S01E23-E24: Plex legt zwei Episoden auf dieselbe Datei, gleicher viewCount und lastViewedAt (D97).
        var pair = items.Where(i => i.Path?.EndsWith("S01E23-Nebel.mkv", StringComparison.Ordinal) == true).ToList();
        Assert.Equal([23, 24], pair.Select(i => i.Episode!.Episode).Order());
        Assert.Equal(2, pair.Select(i => i.Key).Distinct().Count());
    }

    public static TheoryData<string, string, string?, string> Orderings => new()
    {
        // Datei S01E01 (ratingKey 3): je Ordnung eine andere Folge samt eigener ID (IMPORT „Episodenordnung“).
        { "firefly-allLeaves-tmdbAiring.json", "tmdbAiring", "tmdb.aired", "tt0579539" },
        { "firefly-allLeaves-tvdbAiring.json", "tvdbAiring", "tvdb.aired", "tt0579539" },
        { "firefly-allLeaves-tvdbDvd.json", "tvdbDvd", "tvdb.dvd", "tt0579535" },
        { "firefly-allLeaves-tvdbAbsolute.json", "tvdbAbsolute", "tvdb.absolute", "tt0579535" },
        // "" = Ordnung der Bibliothek (section-prefs: aired), eine nicht abbildbare Ordnung → null (D93).
        { "firefly-allLeaves-tvdbAiring.json", "", "tvdb.aired", "tt0579539" },
        { "firefly-allLeaves-tmdbAiring.json", "tmdbGroup-5acfb484c3a368738a004068", null, "tt0579539" },
    };

    [Theory]
    [MemberData(nameof(Orderings))]
    public async Task Firefly_orderings_map_to_the_pair_and_keep_the_file_numbers(string fixture, string seasonType, string? ordering, string imdb)
    {
        var server = ShowServer(PlexFakeServer.Fixture("episode-ordering", fixture), _ => seasonType);

        var items = await Source(server).GetItemsAsync(Connection, new ImportLibrary("2", "Serien", ImportItemKinds.Show, Created), Ct).ToListAsync();

        Assert.Equal(3, items.Count);
        Assert.All(items, i => Assert.Equal((EpisodeOrderingRules.File, ordering), (i.Episode!.Numbering, i.Episode.Ordering)));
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

    public static TheoryData<string, string, SourcePlatform> Platforms => new()
    {
        { "linux", "Linux", SourcePlatform.Posix },
        { "synology", "Linux", SourcePlatform.Posix },
        { "windows", "Windows", SourcePlatform.Windows },
        { "macos", "MacOSX", SourcePlatform.MacOs },
    };

    [Theory]
    [MemberData(nameof(Platforms))]
    public async Task Platform_comes_from_the_root_and_paths_hit_the_locations(string fixture, string platform, SourcePlatform expected)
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

        Assert.Equal(expected, ToCorePlatform(info.Platform));
        Assert.Equal("999de994667db59db4cfe150737d4510ee557eb8", info.SourceInstanceKey);
        foreach (var library in info.Libraries)
        {
            var locations = root["Directory"]!.AsArray().Where(d => (string?)d!["key"] == library.Key)
                .SelectMany(d => d!["Location"]!.AsArray()).Select(l => SourcePaths.Key((string)l!["path"]!, ToCorePlatform(info.Platform)).TrimEnd('/') + "/").ToList();
            var items = await source.GetItemsAsync(Connection, library, Ct).ToListAsync();
            Assert.NotEmpty(items);
            Assert.All(items, i => Assert.Contains(locations, l => SourcePaths.Key(i.Path!, ToCorePlatform(info.Platform)).StartsWith(l, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task Test_reads_the_instance_libraries_and_created_at()
    {
        var scenario = new PlexScenario();

        var info = await Source(scenario.Server).TestAsync(scenario.ContractConnection, Ct);

        Assert.Equal(PlexScenario.MachineIdentifier, info.SourceInstanceKey);
        Assert.Equal("1.43.5.11079-b3b13e506", info.Version);
        Assert.Equal(SourcePlatform.Posix, ToCorePlatform(info.Platform));
        Assert.Equal(["1", "2", "3", "6"], info.Libraries.Select(l => l.Key));
        Assert.Equal([ImportItemKinds.Movie, ImportItemKinds.Show, ImportItemKinds.Show, ImportItemKinds.Show], info.Libraries.Select(l => l.Kind));
        Assert.All(info.Libraries, l => Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_600_000_000), l.CreatedAt));
    }

    public static TheoryData<string, string, bool> Instances => new()
    {
        // Restore der DB auf demselben Server und Umzug mit dem Datenordner: gleicher Schlüssel; neue Installation: neuer (D46).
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
    public async Task Unauthorized_and_unreachable_servers_give_their_codes()
    {
        var scenario = new PlexScenario();
        var wrong = new ImportConnection(PlexFakeServer.Url, "not-a-token");

        var unauthorized = await Assert.ThrowsAsync<SourceUnavailableException>(() => Source(scenario.Server).TestAsync(wrong, Ct));
        scenario.Server.ServerDown = true;
        var unreachable = await Assert.ThrowsAsync<SourceUnavailableException>(() => Source(scenario.Server).TestAsync(scenario.ContractConnection, Ct));

        Assert.Equal(ImportErrors.SourceUnauthorized, unauthorized.Code);
        Assert.Equal("import.source_unauthorized", unauthorized.Code);
        Assert.Equal(ImportErrors.SourceUnreachable, unreachable.Code);
        Assert.DoesNotContain("not-a-token", unauthorized.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pages_are_read_until_the_last_short_page()
    {
        var server = new PlexFakeServer();
        server.On("library/sections/1/all", PlexFakeServer.Fixture("real-anonymized", "linux-movies-owner.json"));

        var items = await Source(server, pageSize: 5).GetItemsAsync(Connection, new ImportLibrary("1", "Filme", ImportItemKinds.Movie, Created), Ct).ToListAsync();

        Assert.Equal(14, items.Count);
        Assert.Equal([0, 5, 10], server.Requests.Select(r => r.Start!.Value));
    }
}
