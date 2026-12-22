using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Plex;
using static Snugshelf.Import.Tests.Plex.PlexTestKit;
using ImportItemKinds = Snugshelf.Addons.Abstractions.Imports.ImportItemKinds;

namespace Snugshelf.Import.Tests.Plex;

/// <summary>
/// Accounts, Zustände und History gegen <see cref="PlexScenario"/> (IMPORT „Account-Typ → lesbare Felder“, „Was
/// <c>viewCount</c> und die History zählen“, D90, D91, H-3, H-4, R-H1).
/// </summary>
public class PlexStatesTests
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
                // Verwaltete Home-User haben bei plex.tv keine E-Mail (shared_servers: email="").
                new ImportAccount("1001", "Heim", null, ImportAccountAccess.Full),
                new ImportAccount("1002", "Freundin", "freundin@example.org", ImportAccountAccess.Full),
                new ImportAccount("1003", "Ehemalig", null, ImportAccountAccess.HistoryOnly),
            ],
            accounts);
        var plexTv = Assert.Single(scenario.Server.Requests, r => r.Host == PlexFakeServer.PlexTvHost);
        Assert.Equal(PlexScenario.OwnerToken, plexTv.Token);
    }

    [Fact]
    public async Task Plex_tv_down_makes_everyone_but_the_owner_unavailable_and_reads_them_from_the_history()
    {
        var scenario = new PlexScenario { Server = { PlexTvDown = true } };
        var source = Source(scenario.Server);

        var accounts = await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync();
        var home = accounts.Single(a => a.Key == "1001");
        var states = await source.GetStatesAsync(scenario.ContractConnection, home, new ImportStateQuery(Libraries), Ct).ToListAsync();

        Assert.Equal(
            [ImportAccountAccess.Full, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable, ImportAccountAccess.Unavailable],
            accounts.Select(a => a.Access));
        // Nur History über den Owner: PlayCount = Zahl der Plays, keine Position, kein Rating, kein Token eines Home-Users.
        var film = states.Single(s => s.SourceItemKey == Key("1", "304"));
        Assert.Equal((true, 4, 0L, (int?)null), (film.Watched, film.PlayCount, film.PositionTicks, film.Rating));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1730929361), film.LastPlayedAt);
        Assert.Equal(12, states.Sum(s => s.Plays.Count));
        Assert.DoesNotContain(scenario.Server.Requests, r => r.Token == PlexScenario.HomeToken);
    }

    [Fact]
    public async Task History_of_three_accounts_gives_plays_with_source_keys_and_counts_deleted_items()
    {
        var scenario = new PlexScenario();
        // „Gesehen markieren“ (viewType 1) liefert history/all eigentlich nie, falls doch: kein Play.
        scenario.ExtraHistory.Add(new JsonObject
        {
            ["historyKey"] = "/status/sessions/history/99999", ["ratingKey"] = "885", ["librarySectionID"] = "1",
            ["type"] = "movie", ["viewedAt"] = 1_740_000_000, ["accountID"] = 1, ["viewType"] = 1,
        });

        var all = await ReadAllAsync(Source(scenario.Server), scenario.ContractConnection);

        Assert.Equal([12, 12, 12, 0], new[] { "1", "1001", "1002", "1003" }.Select(a => all[a].States.Sum(s => s.Plays.Count)));
        // Zwei Einträge ohne ratingKey (gelöschte Items) zählen beim ehemaligen Freund, sonst nichts übersprungen.
        Assert.Equal([0L, 0L, 0L, 2L], new[] { "1", "1001", "1002", "1003" }.Select(a => all[a].Counters.PlaysWithoutSourceItem));
        Assert.All(all.Values, v => Assert.Equal(0, v.Counters.SkippedEntries));
        Assert.Empty(all["1003"].States);
        var keys = all.Values.SelectMany(v => v.States).SelectMany(s => s.Plays).Select(p => p.SourceKey).ToList();
        Assert.Equal(36, keys.Distinct().Count());
        Assert.DoesNotContain(keys, k => k.StartsWith("99999:", StringComparison.Ordinal));

        // Owner: viewCount 2 = History 2, Rating 8 → 80.
        var owner = all["1"].States.ToDictionary(s => s.SourceItemKey);
        var twice = owner[Key("1", "76197")];
        Assert.Equal((true, 2, 80), (twice.Watched, twice.PlayCount, twice.Rating));
        Assert.Equal(["20482:1731829973", "20485:1731830005"], twice.Plays.Select(p => p.SourceKey));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1731830005), twice.WatchedAt);
        // viewCount 3, History 1: PlayCount bleibt viewCount (Offset nach D31 macht der Lauf).
        Assert.Equal((3, 1), (owner[Key("1", "885")].PlayCount, owner[Key("1", "885")].Plays.Count));
        // Teil-Wiedergabe nach einem alten Play: ungesehen, Position, LastPlayedAt = Maximum der Plays, WatchedAt leer.
        var partial = owner[Key("2", "9509")];
        Assert.Equal((false, 0, 600_000 * TimeSpan.TicksPerMillisecond, (DateTimeOffset?)null), (partial.Watched, partial.PlayCount, partial.PositionTicks, partial.WatchedAt));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1728145207), partial.LastPlayedAt);

        // Home-User mit eigenem Token: eigener Zustand.
        var home = all["1001"].States.Single(s => s.SourceItemKey == Key("1", "304"));
        Assert.Equal((4, 90, 4), (home.PlayCount, home.Rating, home.Plays.Count));
        // Freund: nur Bibliothek 3 freigegeben, Bewertung 6,5 → 65 ohne gesehen.
        var rated = all["1002"].States.Single(s => s.SourceItemKey == Key("3", "28040"));
        Assert.Equal((false, 0, 65, 1), (rated.Watched, rated.PlayCount, rated.Rating, rated.Plays.Count));
        Assert.Contains(scenario.Server.Requests, r => r.Token == PlexScenario.FriendToken && r.Path == "library/sections/3/allLeaves");
        Assert.DoesNotContain(scenario.Server.Requests, r => r.Token == PlexScenario.FriendToken && r.Path.StartsWith("library/sections/1/", StringComparison.Ordinal));

        // Tokens nur als Header (Review M-8), History immer über den Owner.
        Assert.All(scenario.Server.Requests, r => Assert.DoesNotContain("token", r.Uri.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.All(scenario.Server.Requests.Where(r => r.Path == "status/sessions/history/all"), r => Assert.Equal(PlexScenario.OwnerToken, r.Token));
    }

    [Fact]
    public async Task States_for_source_item_keys_on_a_fresh_handler_give_the_same_plays_as_a_full_run()
    {
        var scenario = new PlexScenario();
        var full = await ReadAllAsync(Source(scenario.Server), scenario.ContractConnection);
        string[] wanted = [Key("1", "76197"), Key("2", "15338"), Key("2", "9509")];

        // Frische Instanz mit leerem Cache, ohne GetItemsAsync (R-H1: IHistorySync nach einem Neustart).
        var fresh = Source(scenario.Server);
        var owner = (await fresh.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1");
        var before = scenario.Server.Requests.Count;
        var states = await fresh.GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(Libraries, SourceItemKeys: wanted), Ct).ToListAsync();

        Assert.Equal(
            full["1"].States.Where(s => wanted.Contains(s.SourceItemKey)).OrderBy(s => s.SourceItemKey).Select(s => (s.SourceItemKey, s.PlayCount, string.Join(",", s.Plays))),
            states.OrderBy(s => s.SourceItemKey).Select(s => (s.SourceItemKey, s.PlayCount, string.Join(",", s.Plays))));
        var requests = scenario.Server.Requests.Skip(before).ToList();
        Assert.Equal(["15338", "76197", "9509"], requests.Where(r => r.Path == "status/sessions/history/all").Select(r => r.Query["metadataItemID"]).Order());
        Assert.Contains(requests, r => r.Path.StartsWith("library/metadata/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unloadable_mapping_throws_instead_of_reporting_fewer_plays()
    {
        var scenario = new PlexScenario();
        var source = Source(scenario.Server);
        var owner = (await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1");
        scenario.Server.On("library/sections/2/allLeaves", "", System.Net.HttpStatusCode.InternalServerError);

        var error = await Assert.ThrowsAsync<SourceUnavailableException>(async () =>
            await source.GetStatesAsync(scenario.ContractConnection, owner, new ImportStateQuery(Libraries), Ct).ToListAsync());

        Assert.Equal(ImportErrors.SourceBadResponse, error.Code);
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
        // Teil-Wiedergabe mit lastViewedAt danach, ohne Play danach, kommt trotzdem.
        Assert.Contains(states, s => s.SourceItemKey == Key("2", "9509") && s.Plays.Count == 0);
    }

    [Fact]
    public async Task Restore_with_reused_history_key_gives_two_source_keys()
    {
        // Wegwerf-Server a: historyKey 4 nach dem Restore an eine andere Wiedergabe vergeben (D90).
        var server = new PlexFakeServer();
        server.On("library/sections", """{"MediaContainer":{"Directory":[{"key":"1","type":"movie","title":"Filme","createdAt":1795514000}]}}""");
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
        var clock = new ManualClock();
        var cache = new PlexConnectionCache(clock);
        var source = Source(scenario.Server, cache);
        var home = (await source.GetAccountsAsync(scenario.ContractConnection, Ct).ToListAsync()).Single(a => a.Key == "1001");
        int SharedRequests() => scenario.Server.Requests.Count(r => r.Host == PlexFakeServer.PlexTvHost);

        await source.GetStatesAsync(scenario.ContractConnection, home, new ImportStateQuery(["1"]), Ct).ToListAsync();
        Assert.Equal(1, SharedRequests());
        clock.Now += PlexConnectionCache.Lifetime + TimeSpan.FromMinutes(1);
        await source.GetStatesAsync(scenario.ContractConnection, home, new ImportStateQuery(["1"]), Ct).ToListAsync();
        Assert.Equal(2, SharedRequests());

        // Eine andere Verbindung (anderes Owner-Token) teilt den Eintrag nie.
        Assert.NotNull(cache.AccountTokens(scenario.Connection));
        Assert.Null(cache.AccountTokens(scenario.Connection with { Token = "other-owner" }));
        Assert.DoesNotContain(PlexScenario.OwnerToken, PlexConnectionCache.KeyOf(scenario.Connection), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_sessions_map_user_and_item()
    {
        var scenario = new PlexScenario();

        var active = await Source(scenario.Server).GetActiveSessionsAsync(scenario.ContractConnection, Ct);

        // Der Owner meldet sich mit seiner lokalen accountID "1", andere Accounts mit ihrer plex.tv-ID; ohne User übersprungen.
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

        // Eine Liste für den eigenen Zustand, keine zweite für die Abbildung.
        Assert.Equal(listings + 1, scenario.Server.Requests.Count(r => r.Path == "library/sections/1/all"));
    }
}
