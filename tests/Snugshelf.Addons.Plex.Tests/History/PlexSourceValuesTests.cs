using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.HistoryKit;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>One bad value of Plex never fails a run (work package, scope 6).</summary>
public sealed class PlexSourceValuesTests
{
    private const long TooLate = 253_402_300_800;

    private static readonly ImportConnection Connection = new(PlexFakeServer.Url, "values-token");

    private static readonly ImportAccount Owner = new("1", "Owner", null, ImportAccountAccess.Full);

    private static readonly ImportLibrary Movies = new("1", "Movies", ImportItemKinds.Movie, null);

    private static readonly ImportLibrary Shows = new("2", "Shows", ImportItemKinds.Show, null);

    private static JsonObject Movie(string ratingKey, Action<JsonObject>? change = null)
    {
        var movie = new JsonObject
        {
            ["type"] = "movie", ["ratingKey"] = ratingKey, ["guid"] = $"plex://movie/{ratingKey}", ["title"] = "Movie " + ratingKey, ["year"] = 2001, ["addedAt"] = 1_700_000_000,
            ["Guid"] = new JsonArray(new JsonObject { ["id"] = "tmdb://" + ratingKey }),
            ["Media"] = new JsonArray(new JsonObject { ["Part"] = new JsonArray(new JsonObject { ["file"] = $"/data/{ratingKey}.mkv" }) }),
        };
        change?.Invoke(movie);
        return movie;
    }

    private static void SetPath(JsonObject movie, string path) => movie["Media"]![0]!["Part"]![0]!["file"] = path;

    private static JsonObject Play(int number, string ratingKey, long? viewedAt = 1_700_000_000, string? historyKey = null)
    {
        var play = new JsonObject { ["historyKey"] = historyKey ?? $"/status/sessions/history/{number}", ["ratingKey"] = ratingKey, ["librarySectionID"] = "1", ["accountID"] = 1 };
        if (viewedAt is { } at)
            play["viewedAt"] = at;
        return play;
    }

    private static PlexFakeServer Server(IEnumerable<JsonObject> movies, IEnumerable<JsonObject>? history = null)
    {
        var server = new PlexFakeServer();
        server.On("library/sections", """{"MediaContainer":{"Directory":[{"key":"1","type":"movie","title":"Movies"}]}}""");
        server.On("library/sections/1/all", Answer("Metadata", movies));
        server.On("status/sessions/history/all", Answer("Metadata", history ?? []));
        return server;
    }

    private static async Task<ImportItem> OnlyItemAsync(Action<JsonObject> change) =>
        Assert.Single(await Source(Server([Movie("7", change)])).GetItemsAsync(Connection, Movies, Ct).ToListAsync());

    [Fact]
    public async Task An_overlong_title_is_cut_before_the_emoji_and_control_characters_are_removed()
    {
        var cut = await OnlyItemAsync(m => m["title"] = new string('a', 499) + "\U0001F3AC tail");
        var clean = await OnlyItemAsync(m => m["title"] = "Mo\u0000or\n");

        Assert.Equal((new string('a', 499), "Moor"), (cut.Title, clean.Title));
    }

    [Fact]
    public async Task An_item_with_an_unusable_path_stays_with_its_ids_and_no_path()
    {
        foreach (var path in new[] { "/data/" + new string('p', 1_019) + ".mkv", "/data/a\0.mkv" })
        {
            var item = await OnlyItemAsync(m => SetPath(m, path));

            Assert.Equal(("1:plex://movie/7", null), (item.Key, item.Path));
            Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "7" }, item.ExternalIds);
        }
        Assert.Equal("/data/a\nb.mkv", (await OnlyItemAsync(m => SetPath(m, "/data/a\nb.mkv"))).Path);
    }

    [Fact]
    public async Task A_year_or_time_out_of_range_is_absent_and_an_invalid_external_id_is_left_out()
    {
        var item = await OnlyItemAsync(m =>
        {
            m["year"] = 4_294_969_297;
            m["addedAt"] = TooLate;
            m["Guid"] = new JsonArray(new JsonObject { ["id"] = "tmdb://6\u00003" }, new JsonObject { ["id"] = "tvdb://" + new string('9', 257) }, new JsonObject { ["id"] = "imdb://tt7" });
        });

        Assert.Equal((null, null, false), (item.Year, item.AddedAt, item.AddedAtReliable));
        Assert.Equal(new Dictionary<string, string> { ["imdb"] = "tt7" }, item.ExternalIds);
    }

    [Fact]
    public async Task An_episode_number_out_of_range_gives_an_episode_without_numbers()
    {
        var server = new PlexFakeServer();
        server.On("library/sections/2/prefs", """{"MediaContainer":{"Setting":[]}}""");
        server.On("library/sections/2/allLeaves", Answer("Metadata",
        [
            new() { ["type"] = "episode", ["ratingKey"] = "1", ["guid"] = "plex://episode/1", ["parentIndex"] = 1, ["index"] = 4_294_967_297 },
            new() { ["type"] = "episode", ["ratingKey"] = "2", ["guid"] = "plex://episode/2", ["parentIndex"] = 1, ["index"] = 2 },
        ]));

        var items = await Source(server).GetItemsAsync(Connection, Shows, Ct).ToListAsync();

        Assert.Equal([("2:plex://episode/1", null), ("2:plex://episode/2", 2)], items.Select(i => (i.Key, i.Episode?.Episode)));
    }

    [Fact]
    public async Task Items_with_an_unusable_key_are_left_out_with_one_warning_that_names_only_their_number()
    {
        var log = new SourceLog();
        var server = Server(
        [
            Movie("7"),
            Movie("8", m => m["guid"] = "plex://movie/" + new string('g', 512)),
            Movie("9\u0001", m => m.Remove("guid")),
            Movie("10", m => m.Remove("ratingKey")),
            Movie("11", m => m["type"] = "clip"),
        ]);

        var items = await Source(new PlexFixture(server.CreateHandler()), log).GetItemsAsync(Connection, Movies, Ct).ToListAsync();

        Assert.Equal(["1:plex://movie/7"], items.Select(i => i.Key));
        Assert.Equal([(LogLevel.Warning, "3 entries of a Plex library were left out, because their key is missing or cannot be stored")], log.Lines);
    }

    [Fact]
    public async Task Plays_of_an_item_left_out_and_plays_without_a_valid_key_or_time_count_as_skipped()
    {
        var counters = new ImportReadCounters();
        var server = Server(
            [Movie("7", m => m["viewCount"] = 2), Movie("8", m => m["guid"] = "plex://movie/" + new string('g', 512))],
            [
                Play(1, "7"),
                Play(2, "8"),
                Play(3, "7", TooLate),
                Play(4, "7", viewedAt: null),
                Play(5, "7", historyKey: "/status/sessions/history/x5"),
                Play(6, "7", historyKey: "/status/sessions/history/" + new string('6', 512)),
            ]);

        var states = await Source(server).GetStatesAsync(Connection, Owner, new ImportStateQuery(["1"], Counters: counters), Ct).ToListAsync();

        var state = Assert.Single(states);
        Assert.Equal(("1:plex://movie/7", 2), (state.SourceItemKey, state.PlayCount));
        Assert.Equal([new ImportPlay("1:1700000000", DateTimeOffset.FromUnixTimeSeconds(1_700_000_000))], state.Plays);
        Assert.Equal((5L, 0L), (counters.SkippedEntries, counters.PlaysWithoutSourceItem));
    }

    [Fact]
    public async Task State_numbers_are_clamped_and_a_time_out_of_range_is_none()
    {
        var server = Server(
        [
            Movie("7", m =>
            {
                m["viewCount"] = 5_000_000_000;
                m["viewOffset"] = long.MaxValue;
                m["userRating"] = 1e9;
                m["lastViewedAt"] = TooLate;
            }),
            Movie("8", m =>
            {
                m["viewCount"] = -4;
                m["viewOffset"] = -5;
                m["userRating"] = 6.5;
            }),
        ]);
        var source = Source(server);

        var states = await source.GetStatesAsync(Connection, Owner, new ImportStateQuery(["1"]), Ct).ToListAsync();
        var later = await source.GetStatesAsync(Connection, Owner, new ImportStateQuery(["1"], Since: DateTimeOffset.FromUnixTimeSeconds(1_600_000_000)), Ct).ToListAsync();

        Assert.Equal(
            [("1:plex://movie/7", true, int.MaxValue, long.MaxValue, 100, null, null), ("1:plex://movie/8", false, 0, 0L, 65, null, null)],
            states.Select(s => (s.SourceItemKey, s.Watched, s.PlayCount, s.PositionTicks, s.Rating!.Value, s.WatchedAt, s.LastPlayedAt)));
        Assert.Empty(later);
    }

    [Fact]
    public async Task Of_two_libraries_with_one_key_the_first_counts_and_one_with_an_invalid_key_is_left_out()
    {
        var server = Server([Movie("7", m => m["viewCount"] = 1)]);
        server.On("identity", """{"MediaContainer":{"machineIdentifier":"machine","version":"1.4\n3"}}""");
        server.On("", """{"MediaContainer":{"platform":"Linux"}}""");
        server.On("library/sections", Answer("Directory",
        [
            new() { ["key"] = "1", ["type"] = "movie", ["title"] = "Mo\u0000vies", ["createdAt"] = TooLate },
            new() { ["key"] = "1", ["type"] = "show", ["title"] = "Again" },
            new() { ["key"] = "2\u0001", ["type"] = "movie", ["title"] = "Bad" },
            new() { ["key"] = "3", ["type"] = "show", ["title"] = new string('t', 501) },
        ]));
        var source = Source(server);

        var info = await source.TestAsync(Connection, Ct);
        var states = await source.GetStatesAsync(Connection, Owner, new ImportStateQuery(["1"]), Ct).ToListAsync();

        Assert.Equal(("machine", "1.43"), (info.SourceInstanceKey, info.Version));
        Assert.Equal([Movies, new("3", new string('t', 500), ImportItemKinds.Show, null)], info.Libraries);
        Assert.Equal(["1:plex://movie/7"], states.Select(s => s.SourceItemKey));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"machineIdentifier":""}""")]
    [InlineData("""{"machineIdentifier":"a\u0001"}""")]
    public async Task An_unusable_instance_key_is_a_bad_answer(string identity)
    {
        var server = new PlexFakeServer();
        server.On("identity", $$"""{"MediaContainer":{{identity}}}""");

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => Source(server).TestAsync(Connection, Ct));

        Assert.Equal(ImportFailureReason.BadResponse, error.Reason);
    }

    [Fact]
    public async Task An_account_with_an_unusable_key_is_left_out_and_a_bad_name_is_repaired()
    {
        var scenario = new PlexScenario();
        scenario.Server.On("accounts", Answer("Account",
        [
            new() { ["id"] = 0, ["name"] = "" },
            new() { ["id"] = 1, ["name"] = "Ow\u0000ner" },
            new() { ["id"] = new string('8', 201), ["name"] = "Bad" },
            new() { ["id"] = 1001, ["name"] = "\n" },
            new() { ["id"] = 1003, ["name"] = new string('n', 501) },
        ]));
        var log = new SourceLog();

        var accounts = await Source(new PlexFixture(scenario.Server.CreateHandler()), log).GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();

        Assert.Equal(
            [
                new ImportAccount("1", "Owner", null, ImportAccountAccess.Full),
                new ImportAccount("1001", "1001", null, ImportAccountAccess.Full),
                new ImportAccount("1003", new string('n', 500), null, ImportAccountAccess.HistoryOnly),
            ],
            accounts);
        Assert.Equal([(LogLevel.Warning, "1 accounts of a Plex server were left out, because their key cannot be stored")], log.Lines);
    }

    [Fact]
    public async Task A_running_play_with_an_unusable_key_is_left_out()
    {
        static JsonObject Session(string user, string section, string guid, long offset) => new()
        {
            ["User"] = new JsonObject { ["id"] = user }, ["librarySectionID"] = section, ["ratingKey"] = "7", ["guid"] = guid, ["viewOffset"] = offset,
        };
        var server = new PlexFakeServer();
        server.On("status/sessions", Answer("Metadata",
        [
            Session(new string('8', 201), "1", "plex://movie/7", 1),
            Session("1", "1\u0001", "plex://movie/7", 1),
            Session("1", "1", "plex://movie/" + new string('g', 512), 1),
            Session("1", "1", "plex://movie/7", -9),
        ]));

        Assert.Equal([new ImportActivity("1", "1:plex://movie/7", 0)], await Source(server).GetActiveSessionsAsync(Connection, Ct));
    }
}
