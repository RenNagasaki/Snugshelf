using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.HistoryKit;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>
/// The states of chosen items on both sides of <see cref="PlexSource.MaxHistoryRequests"/>. Item <c>n</c> has one play, item 1 a
/// second one without a time; the history also holds a deleted item and an entry without a <c>ratingKey</c>.
/// </summary>
public sealed class PlexHistoryBorderTests
{
    private const string HistoryPath = "status/sessions/history/all";

    private static readonly ImportConnection Connection = new(PlexFakeServer.Url, "border-token");

    private static readonly ImportAccount Owner = new("1", "Owner", null, ImportAccountAccess.Full);

    private static readonly ImportAccount FormerFriend = new("1", "Friend", null, ImportAccountAccess.HistoryOnly);

    private static string Rk(int n) => (10_000 + n).ToString(CultureInfo.InvariantCulture);

    private static string Key(int n) => $"1:plex://border/{n}";

    private static JsonObject Movie(int n) => new() { ["type"] = "movie", ["ratingKey"] = Rk(n), ["guid"] = $"plex://border/{n}", ["librarySectionID"] = 1, ["viewCount"] = 1 };

    private static JsonObject Play(int number, string? ratingKey, long? viewedAt)
    {
        var play = new JsonObject { ["historyKey"] = $"/status/sessions/history/{number}", ["librarySectionID"] = "1", ["accountID"] = 1 };
        if (ratingKey is not null)
            play["ratingKey"] = ratingKey;
        if (viewedAt is { } at)
            play["viewedAt"] = at;
        return play;
    }

    private static PlexFakeServer Server(int items, int playsPerItem = 1)
    {
        var movies = Enumerable.Range(1, items).Select(Movie).ToList();
        List<JsonObject> history =
        [
            .. Enumerable.Range(1, items).SelectMany(n => Enumerable.Range(0, playsPerItem).Select(p => Play((n * 10) + p, Rk(n), 1_700_000_000 + (n * 10) + p))),
            Play(900_001, Rk(1), null),
            Play(900_002, "99", 1_700_900_002),
            Play(900_003, null, 1_700_900_003),
        ];
        var server = new PlexFakeServer();
        server.On("library/sections", """{"MediaContainer":{"Directory":[{"key":"1","type":"movie","title":"Movies"}]}}""");
        server.On("library/sections/1/all", Answer("Metadata", movies));
        server.On(r => r.Path == HistoryPath
            ? new PlexResponse(HttpStatusCode.OK, Answer("Metadata", history.Where(h => !r.Query.TryGetValue("metadataItemID", out var id) || (string?)h["ratingKey"] == id)))
            : null);
        server.On(r => r.Path.StartsWith("library/metadata/", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, Answer("Metadata", movies.IntersectBy(r.Path["library/metadata/".Length..].Split(','), m => (string)m["ratingKey"]!)))
            : null);
        return server;
    }

    private static async Task<(List<string> States, ImportReadCounters Counters, List<PlexRequest> Requests)> ReadAsync(int items, ImportAccount account)
    {
        var server = Server(items);
        var counters = new ImportReadCounters();
        var states = await Source(server).GetStatesAsync(Connection, account,
            new ImportStateQuery(["1"], SourceItemKeys: [.. Enumerable.Range(1, items).Select(Key)], Counters: counters), Ct).ToListAsync();
        return ([.. states.Select(s => $"{s.SourceItemKey} {s.PlayCount} {s.LastPlayedAt?.ToUnixTimeSeconds()} {string.Join(",", s.Plays.Select(p => p.SourceKey))}")], counters, [.. server.Requests]);
    }

    [Theory]
    [InlineData(ImportAccountAccess.Full)]
    [InlineData(ImportAccountAccess.HistoryOnly)]
    public async Task Both_sides_of_the_border_give_the_same_states_and_counters(ImportAccountAccess access)
    {
        var account = access == ImportAccountAccess.Full ? Owner : FormerFriend;

        var below = await ReadAsync(200, account);
        var above = await ReadAsync(201, account);

        Assert.Equal(200, below.States.Count);
        Assert.Contains($"{Key(7)} 1 1700000070 70:1700000070", below.States);
        Assert.Equal([$"{Key(201)} 1 1700002010 2010:1700002010"], above.States.Except(below.States));
        Assert.Equal(201, above.States.Count);
        Assert.Equal((1L, 0L), (below.Counters.SkippedEntries, below.Counters.PlaysWithoutSourceItem));
        Assert.Equal((1L, 0L), (above.Counters.SkippedEntries, above.Counters.PlaysWithoutSourceItem));
    }

    [Fact]
    public async Task Up_to_200_rating_keys_are_asked_one_by_one_and_more_with_one_history()
    {
        var below = (await ReadAsync(200, Owner)).Requests;
        var above = (await ReadAsync(201, Owner)).Requests;

        Assert.Equal(Enumerable.Range(1, 200).Select(Rk), below.Where(r => r.Path == HistoryPath).Select(r => r.Query["metadataItemID"]));
        Assert.Equal(["?accountID=1"], above.Where(r => r.Path == HistoryPath).Select(r => r.Uri.Query));
        // The deleted item of the whole history does not load the map again.
        Assert.Equal((1, 1), (below.Count(r => r.Path == "library/sections/1/all"), above.Count(r => r.Path == "library/sections/1/all")));
        Assert.Equal((4, 5), (below.Count(r => r.Path.StartsWith("library/metadata/", StringComparison.Ordinal)), above.Count(r => r.Path.StartsWith("library/metadata/", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task The_whole_history_is_read_page_by_page_and_keeps_the_time_filter()
    {
        var server = Server(1_000, playsPerItem: 2);

        var states = await Source(server).GetStatesAsync(Connection, FormerFriend,
            new ImportStateQuery(["1"], DateTimeOffset.FromUnixTimeSeconds(1_700_000_020), [.. Enumerable.Range(1, 1_000).Select(Key)]), Ct).ToListAsync();

        Assert.Equal([0, 500, 1_000, 1_500, 2_000], server.Requests.Where(r => r.Path == HistoryPath).Select(r => r.Start!.Value));
        Assert.All(server.Requests.Where(r => r.Path == HistoryPath), r => Assert.Equal("1700000020", r.Query["viewedAt>"]));
        // 1,000 items with two plays each, without the two plays of item 1 and the first one of item 2.
        Assert.Equal((999, 1_997), (states.Count, states.Sum(s => s.Plays.Count)));
    }

    [Theory]
    [InlineData(ImportAccountAccess.Full)]
    [InlineData(ImportAccountAccess.HistoryOnly)]
    public async Task A_history_sync_for_10000_items_asks_the_history_once_page_by_page(ImportAccountAccess access)
    {
        var (states, counters, requests) = await ReadAsync(10_000, access == ImportAccountAccess.Full ? Owner : FormerFriend);

        Assert.Equal((10_000, 1L, 0L), (states.Count, counters.SkippedEntries, counters.PlaysWithoutSourceItem));
        // 10,003 entries in pages of 500.
        Assert.Equal(Enumerable.Range(0, 21).Select(p => p * 500), requests.Where(r => r.Path == HistoryPath).Select(r => r.Start!.Value));
    }

    [Fact]
    public async Task An_unknown_item_in_the_history_loads_the_map_once_again_and_then_counts_as_skipped()
    {
        var server = Server(3);
        var source = Source(server);
        var counters = new ImportReadCounters();
        Assert.Equal(3, (await source.GetItemsAsync(Connection, new ImportLibrary("1", "Movies", ImportItemKinds.Movie, null), Ct).ToListAsync()).Count);
        server.On("library/sections/1/all", Answer("Metadata", Enumerable.Range(1, 4).Select(Movie)));
        server.On(HistoryPath, Answer("Metadata", [Play(1, Rk(4), 1_700_000_001), Play(2, "98", 1_700_000_002), Play(3, "99", 1_700_000_003), Play(4, null, 1_700_000_004)]));

        var states = await source.GetStatesAsync(Connection, FormerFriend, new ImportStateQuery(["1"], Counters: counters), Ct).ToListAsync();

        Assert.Equal([(Key(4), "1:1700000001")], states.Select(s => (s.SourceItemKey, Assert.Single(s.Plays).SourceKey)));
        Assert.Equal((2L, 1L), (counters.SkippedEntries, counters.PlaysWithoutSourceItem));
        Assert.Equal(2, server.Requests.Count(r => r.Path == "library/sections/1/all"));
    }

    [Fact]
    public async Task A_map_that_cannot_be_loaded_again_is_an_outage()
    {
        var server = Server(3);
        var source = Source(server);
        await source.GetItemsAsync(Connection, new ImportLibrary("1", "Movies", ImportItemKinds.Movie, null), Ct).ToListAsync();
        server.On("library/sections/1/all", "", HttpStatusCode.InternalServerError);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(async () =>
            await source.GetStatesAsync(Connection, FormerFriend, new ImportStateQuery(["1"]), Ct).ToListAsync());

        Assert.Equal(ImportFailureReason.BadResponse, error.Reason);
    }
}
