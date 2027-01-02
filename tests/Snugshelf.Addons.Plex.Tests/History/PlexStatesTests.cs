using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.HistoryKit;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>
/// Accounts, states and history against <see cref="PlexScenario"/> (IMPORT "Account type to readable fields", "What
/// <c>viewCount</c> and the history count", D90, D91, H-3, H-4, R-H1).
/// </summary>
public sealed class PlexStatesTests
{
    private static readonly string[] Libraries = ["1", "2", "3", "6"];

    private static string Key(string section, string ratingKey) => $"{section}:plex://synthetic/{ratingKey}";

    [Fact]
    public async Task Accounts_are_full_with_a_token_and_history_only_without()
    {
        var scenario = new PlexScenario();

        var accounts = await Source(scenario.Server).GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();

        Assert.Equal(
            [
                new ImportAccount("1", "Besitzer", null, ImportAccountAccess.Full),
                // Managed home users have no mail at plex.tv (shared_servers: email="").
                new ImportAccount("1001", "Heim", null, ImportAccountAccess.Full),
                new ImportAccount("1002", "Freundin", "freundin@example.org", ImportAccountAccess.Full),
                new ImportAccount("1003", "Ehemalig", null, ImportAccountAccess.HistoryOnly),
            ],
            accounts);
        Assert.Equal(["accounts", "identity", $"api/servers/{PlexScenario.MachineIdentifier}/shared_servers"], scenario.Server.Requests.Select(r => r.Path));
        var plexTv = Assert.Single(scenario.Server.Requests, r => r.Host == PlexFakeServer.PlexTvHost);
        Assert.Equal(PlexScenario.OwnerToken, plexTv.Token);
    }

    [Fact]
    public async Task Plex_tv_down_makes_everyone_but_the_owner_unavailable_and_reads_them_from_the_history()
    {
        var scenario = new PlexScenario { Server = { PlexTvDown = true } };
        var log = new SourceLog();
        var source = Source(new PlexFixture(scenario.Server.CreateHandler()), log);

        var accounts = await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();
        var home = accounts.Single(a => a.Key == "1001");
        var states = await source.GetStatesAsync(scenario.ContractConnection, home, new ImportStateQuery(Libraries), Ct).ToListAsync();

        Assert.Equal(
            [ImportAccountAccess.Full, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable],
            accounts.Select(a => a.Access));
        // Only the history through the owner: no position, no rating, no token of a home user.
        var film = states.Single(s => s.SourceItemKey == Key("1", "304"));
        Assert.Equal((true, 4, 0L, (int?)null), (film.Watched, film.PlayCount, film.PositionTicks, film.Rating));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1730929361), film.LastPlayedAt);
        Assert.Equal(12, states.Sum(s => s.Plays.Count));
        Assert.DoesNotContain(scenario.Server.Requests, r => r.Token == PlexScenario.HomeToken);
        Assert.Equal(
            [(LogLevel.Warning, "plex.tv did not give the server tokens for plex.test:32400 (import.source_unreachable), accounts other than the owner are unavailable")],
            log.Lines);
    }

    [Fact]
    public async Task History_of_three_accounts_gives_plays_with_source_keys_and_counts_deleted_items()
    {
        var scenario = new PlexScenario();
        // history/all should never hold "mark as watched" (viewType 1); if it does, it is no play.
        scenario.ExtraHistory.Add(new JsonObject
        {
            ["historyKey"] = "/status/sessions/history/99999", ["ratingKey"] = "885", ["librarySectionID"] = "1",
            ["type"] = "movie", ["viewedAt"] = 1_740_000_000, ["accountID"] = 1, ["viewType"] = 1,
        });

        var all = await ReadAllAsync(Source(scenario.Server), scenario.ContractConnection);

        Assert.Equal([12, 12, 12, 0], new[] { "1", "1001", "1002", "1003" }.Select(a => all[a].States.Sum(s => s.Plays.Count)));
        // The former friend has two entries without a ratingKey (deleted items).
        Assert.Equal([0L, 0L, 0L, 2L], new[] { "1", "1001", "1002", "1003" }.Select(a => all[a].Counters.PlaysWithoutSourceItem));
        Assert.All(all.Values, v => Assert.Equal(0, v.Counters.SkippedEntries));
        Assert.Empty(all["1003"].States);
        var keys = all.Values.SelectMany(v => v.States).SelectMany(s => s.Plays).Select(p => p.SourceKey).ToList();
        Assert.Equal(36, keys.Distinct().Count());
        Assert.DoesNotContain(keys, k => k.StartsWith("99999:", StringComparison.Ordinal));

        // Owner: viewCount 2 and two plays, userRating 8.
        var owner = all["1"].States.ToDictionary(s => s.SourceItemKey);
        var twice = owner[Key("1", "76197")];
        Assert.Equal((true, 2, 80), (twice.Watched, twice.PlayCount, twice.Rating));
        Assert.Equal(["20482:1731829973", "20485:1731830005"], twice.Plays.Select(p => p.SourceKey));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1731830005), twice.WatchedAt);
        // viewCount 3, one play: the play count stays viewCount (the run makes the offset of D31).
        Assert.Equal((3, 1), (owner[Key("1", "885")].PlayCount, owner[Key("1", "885")].Plays.Count));
        // A partial play after an old play: not watched, the last play from the history.
        var partial = owner[Key("2", "9509")];
        Assert.Equal((false, 0, 600_000 * TimeSpan.TicksPerMillisecond, (DateTimeOffset?)null), (partial.Watched, partial.PlayCount, partial.PositionTicks, partial.WatchedAt));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1728145207), partial.LastPlayedAt);

        // A home user with a token has a state of its own.
        var home = all["1001"].States.Single(s => s.SourceItemKey == Key("1", "304"));
        Assert.Equal((4, 90, 4), (home.PlayCount, home.Rating, home.Plays.Count));
        // The friend sees only library 3 and rated 6.5 without watching.
        var rated = all["1002"].States.Single(s => s.SourceItemKey == Key("3", "28040"));
        Assert.Equal((false, 0, 65, 1), (rated.Watched, rated.PlayCount, rated.Rating, rated.Plays.Count));
        Assert.Contains(scenario.Server.Requests, r => r.Token == PlexScenario.FriendToken && r.Path == "library/sections/3/allLeaves");
        Assert.DoesNotContain(scenario.Server.Requests, r => r.Token == PlexScenario.FriendToken && r.Path.StartsWith("library/sections/1/", StringComparison.Ordinal));

        // Tokens only as a header (review M-8), the history always through the owner.
        Assert.All(scenario.Server.Requests, r => Assert.DoesNotContain("token", r.Uri.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.All(scenario.Server.Requests.Where(r => r.Path == "status/sessions/history/all"), r => Assert.Equal(PlexScenario.OwnerToken, r.Token));
    }

    [Fact]
    public async Task States_for_source_item_keys_on_a_fresh_handler_give_the_same_plays_as_a_full_run()
    {
        var scenario = new PlexScenario();
        var full = await ReadAllAsync(Source(scenario.Server), scenario.ContractConnection);
        string[] wanted = [Key("1", "76197"), Key("2", "15338"), Key("2", "9509")];

        // An empty cache and no GetItemsAsync before (R-H1: the history sync after a restart).
        var fresh = Source(scenario.Server);
        var owner = (await fresh.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1");
        var before = scenario.Server.Requests.Count;
        var states = await fresh.GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(Libraries, SourceItemKeys: wanted), Ct).ToListAsync();

        Assert.Equal(
            full["1"].States.Where(s => wanted.Contains(s.SourceItemKey)).OrderBy(s => s.SourceItemKey).Select(s => (s.SourceItemKey, s.PlayCount, string.Join(",", s.Plays))),
            states.OrderBy(s => s.SourceItemKey).Select(s => (s.SourceItemKey, s.PlayCount, string.Join(",", s.Plays))));
        var requests = scenario.Server.Requests.Skip(before).ToList();
        Assert.Equal(["15338", "76197", "9509"], requests.Where(r => r.Path == "status/sessions/history/all").Select(r => r.Query["metadataItemID"]));
        Assert.Equal(["library/metadata/15338,76197,9509"], requests.Where(r => r.Path.StartsWith("library/metadata/", StringComparison.Ordinal)).Select(r => r.Path));
    }

    [Fact]
    public async Task Unloadable_mapping_throws_instead_of_reporting_fewer_plays()
    {
        var scenario = new PlexScenario();
        var source = Source(scenario.Server);
        var owner = (await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1");
        scenario.Server.On("library/sections/2/allLeaves", "", System.Net.HttpStatusCode.InternalServerError);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(async () =>
            await source.GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(Libraries), Ct).ToListAsync());

        Assert.Equal(ImportFailureReason.BadResponse, error.Reason);
    }

    [Fact]
    public async Task A_library_the_server_no_longer_has_is_an_outage()
    {
        var scenario = new PlexScenario();
        var owner = new ImportAccount("1", "Owner", null, ImportAccountAccess.Full);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(async () =>
            await Source(scenario.Server).GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(["77"]), Ct).ToListAsync());

        Assert.Equal((ImportFailureReason.Unreachable, "The server has no library 77."), (error.Reason, error.Message));
    }

    [Fact]
    public async Task Since_limits_plays_and_states_to_later_changes()
    {
        var scenario = new PlexScenario();
        var source = Source(scenario.Server);
        var owner = (await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1");
        var since = DateTimeOffset.FromUnixTimeSeconds(1_731_830_000);

        var states = await source.GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(Libraries, Since: since), Ct).ToListAsync();

        Assert.All(states.SelectMany(s => s.Plays), p => Assert.True(p.PlayedAt > since));
        Assert.Equal(["20485", "20489", "20590", "21905", "22520", "22523"], states.SelectMany(s => s.Plays).Select(p => p.SourceKey.Split(':')[0]).Order());
        Assert.Equal("1731830000", scenario.Server.Requests.Last(r => r.Path == "status/sessions/history/all").Query["viewedAt>"]);
        // A partial play with a later lastViewedAt but no later play comes too.
        Assert.Contains(states, s => s.SourceItemKey == Key("2", "9509") && s.Plays.Count == 0);
    }

    [Fact]
    public async Task Restore_with_reused_history_key_gives_two_source_keys()
    {
        // Throwaway server a: historyKey 4 went to another play after the restore (D90).
        var server = new PlexFakeServer();
        server.On("library/sections", """{"MediaContainer":{"Directory":[{"key":"1","type":"movie","title":"Movies","createdAt":1795514000}]}}""");
        server.On("library/sections/1/all", PlexFakeServer.Fixture("fresh-servers", "a-sections-1-all.json"));
        var after = PlexFakeServer.Fixture("fresh-servers", "a-history-all-after-db-restore.json");
        var before = JsonNode.Parse(after)!;
        before["MediaContainer"]!["Metadata"]![1]!["viewedAt"] = 1_795_514_700;
        var connection = new ImportConnection(PlexFakeServer.Url, "fresh-token");
        var owner = new ImportAccount("1", "Administrator", null, ImportAccountAccess.Full);

        async Task<List<ImportPlay>> PlaysAsync(string history)
        {
            server.On("status/sessions/history/all", history);
            var states = await Source(server).GetStatesAsync(connection, owner, new ImportStateQuery(["1"]), Ct).ToListAsync();
            return [.. states.SelectMany(s => s.Plays)];
        }

        var first = await PlaysAsync(before.ToJsonString());
        var second = await PlaysAsync(after);

        Assert.Contains("4:1795514700", first.Select(p => p.SourceKey));
        Assert.Contains("4:1795514958", second.Select(p => p.SourceKey));
        Assert.Equal(["3:1795514629"], first.Select(p => p.SourceKey).Intersect(second.Select(p => p.SourceKey)));
    }

    [Fact]
    public async Task Account_tokens_live_one_hour_per_connection()
    {
        var scenario = new PlexScenario();
        var plex = new PlexFixture(scenario.Server.CreateHandler());
        var source = Source(plex);
        var home = (await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1001");
        int SharedRequests() => scenario.Server.Requests.Count(r => r.Host == PlexFakeServer.PlexTvHost);

        await source.GetStatesAsync(scenario.ContractConnection, home, new ImportStateQuery(["1"]), Ct).ToListAsync();
        Assert.Equal(1, SharedRequests());
        plex.Clock.Advance(PlexConnectionCache.Lifetime + TimeSpan.FromMinutes(1));
        await source.GetStatesAsync(scenario.ContractConnection, home, new ImportStateQuery(["1"]), Ct).ToListAsync();
        Assert.Equal(2, SharedRequests());

        // Another connection (another owner token) never shares the entry.
        var connection = scenario.ContractConnection;
        Assert.Equal(PlexScenario.HomeToken, plex.Connections.AccountTokens(connection)!["1001"]);
        Assert.Null(plex.Connections.AccountTokens(connection with { Token = "other-owner" }));
        Assert.DoesNotContain(PlexScenario.OwnerToken, PlexConnectionCache.KeyOf(connection), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_full_account_whose_token_is_gone_is_an_outage()
    {
        var scenario = new PlexScenario();
        var gone = new ImportAccount("1003", "Gone", null, ImportAccountAccess.Full);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(async () =>
            await Source(scenario.Server).GetStatesAsync(scenario.ContractConnection, gone, new ImportStateQuery(["1"]), Ct).ToListAsync());

        Assert.Equal((ImportFailureReason.Unreachable, "plex.tv has no server token for account 1003 any more."), (error.Reason, error.Message));
    }

    [Fact]
    public async Task Active_sessions_map_user_and_item()
    {
        var scenario = new PlexScenario();

        var active = await Source(scenario.Server).GetActiveSessionsAsync(scenario.ContractConnection, Ct);

        // The owner comes with the local account id "1", others with their plex.tv id; one without a user is left out.
        Assert.Equal(
            [
                new ImportActivity("1", Key("2", "15338"), 69_000 * TimeSpan.TicksPerMillisecond),
                new ImportActivity("1002", Key("3", "80163"), 30_362 * TimeSpan.TicksPerMillisecond),
            ],
            active);
    }

    [Fact]
    public async Task Items_of_the_scenario_fill_the_mapping_so_states_need_no_second_listing()
    {
        var scenario = new PlexScenario();
        var source = Source(scenario.Server);
        var movies = (await source.TestAsync(scenario.ContractConnection, Ct)).Libraries.Single(l => l.Kind == ImportItemKinds.Movie);
        Assert.Equal(5, (await source.GetItemsAsync(scenario.ContractConnection, movies, Ct).ToListAsync()).Count);
        var owner = (await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1");
        var listings = scenario.Server.Requests.Count(r => r.Path == "library/sections/1/all");

        await source.GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(["1"]), Ct).ToListAsync();

        // One list for the own state, no second one for the map.
        Assert.Equal(listings + 1, scenario.Server.Requests.Count(r => r.Path == "library/sections/1/all"));
    }
}
