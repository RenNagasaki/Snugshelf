using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.AccountFixture;

namespace Snugshelf.Addons.Plex.Tests;

/// <summary>
/// Watchlists through discover (owner) and the community GraphQL query (friends), GUIDs through metadata.provider, the
/// waits after a 429. Recorded shapes per IMPORT "Unofficial Plex endpoints", anonymized.
/// </summary>
public sealed class PlexWatchlistTests
{
    private const int PageSize = 100;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AccountFixture Plex()
    {
        var plex = new AccountFixture().WithUsers();
        Title(plex, "m-movie", "movie", "Moor", 2001, "tmdb://501", "imdb://tt0000501");
        Title(plex, "m-show", "show", "Basalt", 2010, "tvdb://9001", "tvdb://9002", "tmdb://902");
        Title(plex, "m-notmdb", "movie", "Nebel", 1999, "imdb://tt0000777");
        Title(plex, "m-friend", "movie", "Ufer", 2020, "tmdb://777");
        return plex;
    }

    private static void Title(AccountFixture plex, string id, string type, string title, long year, params string[] guids) =>
        plex.Answer(Metadata, "library/metadata/" + id, MetadataBody(id, type, title, year, guids));

    private static string MetadataBody(string id, string type, string title, long year, params string[] guids) => new JsonObject
    {
        ["MediaContainer"] = new JsonObject
        {
            ["Metadata"] = new JsonArray(new JsonObject
            {
                ["ratingKey"] = id, ["type"] = type, ["title"] = title, ["year"] = year,
                ["Guid"] = new JsonArray([.. guids.Select(g => (JsonNode)new JsonObject { ["id"] = g })]),
            }),
        },
    }.ToJsonString();

    private static void OwnWatchlist(AccountFixture plex, params (string Id, string Type, long? WatchlistedAt)[] entries)
    {
        var metadata = new JsonArray([.. entries.Select(e => (JsonNode)new JsonObject
        {
            ["ratingKey"] = e.Id, ["type"] = e.Type, ["title"] = "x", ["watchlistedAt"] = e.WatchlistedAt,
        })]);
        plex.Answer(Discover, "library/sections/watchlist/all", new JsonObject { ["MediaContainer"] = new JsonObject { ["Metadata"] = metadata } }.ToJsonString());
    }

    /// <summary><paramref name="count"/> titles nobody asked for yet, each answer one second later.</summary>
    private static void SlowUnknownTitles(AccountFixture plex, int count)
    {
        OwnWatchlist(plex, [.. Enumerable.Range(0, count).Select(i => ("u" + i, "movie", (long?)null))]);
        plex.Server.On(r =>
        {
            if (r.Host != Metadata)
                return null;
            plex.Clock.Advance(TimeSpan.FromSeconds(1));
            var id = r.Path[(r.Path.LastIndexOf('/') + 1)..];
            return new PlexResponse(HttpStatusCode.OK, MetadataBody(id, "movie", "Title " + id, 2000, "tmdb://" + id[1..]));
        });
    }

    private static Task<ImportWatchlistRead> ReadAsync(AccountFixture plex, ImportAccount account) => plex.Watchlists.ReadAsync(Connection, account, Ct);

    [Fact]
    public async Task The_owner_watchlist_resolves_every_id_and_keeps_the_watchlist_date()
    {
        var plex = Plex();
        OwnWatchlist(plex, ("m-movie", "movie", 1_700_000_000), ("m-show", "show", null));

        var read = await ReadAsync(plex, Owner);

        Assert.False(read.Private);
        Assert.Equal(2, read.Entries.Count);
        var movie = read.Entries[0];
        Assert.Equal(("movie", "Moor", 2001), (movie.Kind, movie.Title, movie.Year));
        Assert.Equal([new ImportExternalId("tmdb", "501"), new ImportExternalId("imdb", "tt0000501")], movie.ExternalIds);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), movie.AddedAt);
        var show = read.Entries[1];
        Assert.Equal(("series", "Basalt", 2010, null), (show.Kind, show.Title, show.Year, show.AddedAt));
        Assert.Equal([new ImportExternalId("tvdb", "9001"), new ImportExternalId("tvdb", "9002"), new ImportExternalId("tmdb", "902")], show.ExternalIds);
        Assert.Equal(
            ["GET discover.provider.plex.tv/library/sections/watchlist/all", "GET metadata.provider.plex.tv/library/metadata/m-movie?includeGuids=1",
                "GET metadata.provider.plex.tv/library/metadata/m-show?includeGuids=1"],
            plex.Calls);
        Assert.All(plex.Server.Requests, r => Assert.Equal((OwnerToken, "snugshelf-import"), (r.Token, r.ClientIdentifier)));
    }

    [Fact]
    public async Task An_entry_without_a_tmdb_id_is_returned_without_one_for_the_host_to_skip()
    {
        var plex = Plex();
        OwnWatchlist(plex, ("m-notmdb", "movie", null));

        var read = await ReadAsync(plex, Owner);

        Assert.Equal([new ImportExternalId("imdb", "tt0000777")], Assert.Single(read.Entries).ExternalIds);
    }

    [Fact]
    public async Task The_owner_watchlist_is_read_page_by_page()
    {
        var plex = Plex();
        OwnWatchlist(plex, [.. Enumerable.Range(0, PageSize + 5).Select(_ => ("m-movie", "movie", (long?)null))]);

        var read = await ReadAsync(plex, Owner);

        Assert.Equal(PageSize + 5, read.Entries.Count);
        Assert.Equal([(0, PageSize), (PageSize, PageSize)],
            plex.Server.Requests.Where(r => r.Path == "library/sections/watchlist/all").Select(r => (r.Start!.Value, r.Size!.Value)));
        Assert.Single(plex.Server.Requests, r => r.Host == Metadata);
    }

    [Fact]
    public async Task A_friend_watchlist_goes_through_graphql_with_the_owner_token_and_the_friend_uuid()
    {
        var plex = Plex();
        plex.Server.On(r => r.Host == Community && r.Path == "api" && r.Method == "POST" && r.Body!.Contains("\"friend-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, """{"data":{"user":{"watchlist":{"nodes":[{"id":"m-friend","title":"Ufer","type":"MOVIE"}],"pageInfo":{"hasNextPage":false,"endCursor":"c1"}}}}}""")
            : null);

        var read = await ReadAsync(plex, Friend);

        var entry = Assert.Single(read.Entries);
        Assert.Equal(("movie", "Ufer", 2020, null), (entry.Kind, entry.Title, entry.Year, entry.AddedAt));
        Assert.Equal([new ImportExternalId("tmdb", "777")], entry.ExternalIds);
        Assert.Equal(OwnerToken, Assert.Single(plex.Server.Requests, r => r.Host == Community).Token);
    }

    [Fact]
    public async Task A_friend_watchlist_goes_on_at_the_end_cursor_until_the_last_page()
    {
        var plex = Plex();
        plex.Server.On(r => r.Host != Community ? null : new PlexResponse(HttpStatusCode.OK, r.Body!.Contains("\"after\":\"c1\"", StringComparison.Ordinal)
            ? """{"data":{"user":{"watchlist":{"nodes":[{"id":"m-show","title":"Basalt","type":"SHOW"}],"pageInfo":{"hasNextPage":false,"endCursor":"c2"}}}}}"""
            : """{"data":{"user":{"watchlist":{"nodes":[{"id":"m-friend","title":"Ufer","type":"MOVIE"}],"pageInfo":{"hasNextPage":true,"endCursor":"c1"}}}}}"""));

        var read = await ReadAsync(plex, Friend);

        Assert.Equal(["Ufer", "Basalt"], read.Entries.Select(e => e.Title));
        var variables = plex.Server.Requests.Where(r => r.Host == Community).Select(r => JsonNode.Parse(r.Body!)!["variables"]!.ToJsonString());
        Assert.Equal(["""{"uuid":"friend-uuid","first":100}""", """{"uuid":"friend-uuid","first":100,"after":"c1"}"""], variables);
    }

    [Fact]
    public async Task A_friend_who_hides_the_watchlist_counts_as_private()
    {
        var plex = Plex();
        plex.Server.On(r => r.Host == Community && r.Body!.Contains("\"hidden-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, """{"errors":[{"message":"Forbidden"}],"data":{"user":null}}""") : null);

        var read = await ReadAsync(plex, Hidden);

        Assert.True(read.Private);
        Assert.Empty(read.Entries);
    }

    [Fact]
    public async Task A_friend_answered_with_403_counts_as_private()
    {
        var plex = Plex().Answer(Community, "api", "", HttpStatusCode.Forbidden);

        Assert.True((await ReadAsync(plex, Friend)).Private);
    }

    [Fact]
    public async Task An_account_unknown_to_plex_tv_counts_as_private_without_a_graphql_call()
    {
        var plex = Plex();

        var read = await ReadAsync(plex, Account("4711"));

        Assert.True(read.Private);
        Assert.DoesNotContain(plex.Server.Requests, r => r.Host == Community);
    }

    [Fact]
    public async Task Three_429_answers_end_with_rate_limited_after_two_waits()
    {
        var plex = Plex().Answer(Discover, "library/sections/watchlist/all", "", HttpStatusCode.TooManyRequests);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => ReadAsync(plex, Owner));

        Assert.Equal(ImportFailureReason.RateLimited, error.Reason);
        Assert.Equal(3, plex.Server.Requests.Count(r => r.Host == Discover));
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], plex.Clock.Waits);
    }

    [Fact]
    public async Task A_429_followed_by_an_answer_is_retried_and_honours_a_shorter_retry_after()
    {
        var plex = Plex();
        OwnWatchlist(plex, ("m-movie", "movie", null));
        var calls = 0;
        plex.Server.On(r => r.Host == Discover && Interlocked.Increment(ref calls) == 1
            ? new PlexResponse(HttpStatusCode.TooManyRequests, "", RetryAfter: TimeSpan.FromSeconds(1)) : null);

        var read = await ReadAsync(plex, Owner);

        Assert.Equal("Moor", Assert.Single(read.Entries).Title);
        Assert.Equal([TimeSpan.FromSeconds(1)], plex.Clock.Waits);
    }

    [Fact]
    public async Task A_title_that_answers_only_at_its_last_try_is_still_read()
    {
        var plex = Plex();
        OwnWatchlist(plex, ("m-movie", "movie", null), ("m-show", "show", null));
        var calls = 0;
        plex.Server.On(r => r.Path == "library/metadata/m-movie" && Interlocked.Increment(ref calls) < 3
            ? new PlexResponse(HttpStatusCode.TooManyRequests, "") : null);

        var read = await ReadAsync(plex, Owner);

        Assert.Equal(["Moor", "Basalt"], read.Entries.Select(e => e.Title));
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], plex.Clock.Waits);
    }

    [Fact]
    public async Task A_resolved_id_is_cached_across_reads()
    {
        var plex = Plex();
        OwnWatchlist(plex, ("m-movie", "movie", null));

        await ReadAsync(plex, Owner);
        await ReadAsync(plex, Owner);

        Assert.Single(plex.Server.Requests, r => r.Host == Metadata);
    }

    [Fact]
    public async Task The_account_profile_uses_the_plex_tv_title_and_picture()
    {
        var profile = await Plex().Profiles.GetAsync(Connection, Friend, Ct);

        Assert.Equal(new ImportAccountProfile("Friend", new Uri("https://plex.tv/users/friend/avatar")), profile);
    }

    [Fact]
    public async Task A_watchlist_of_500_unknown_titles_at_one_second_each_is_read_completely()
    {
        var plex = Plex();
        SlowUnknownTitles(plex, 500);

        var read = await ReadAsync(plex, Owner);

        Assert.Equal(Enumerable.Range(0, 500).Select(i => $"Title u{i}"), read.Entries.Select(e => e.Title));
        Assert.Equal(500, plex.Server.Requests.Count(r => r.Host == Metadata));
    }

    [Fact]
    public async Task A_watchlist_longer_than_14_minutes_is_an_outage_and_the_next_read_goes_on_where_it_ended()
    {
        var plex = Plex();
        SlowUnknownTitles(plex, 1000);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => ReadAsync(plex, Owner));
        var asked = plex.Server.Requests.Count(r => r.Host == Metadata);
        var second = await ReadAsync(plex, Owner);

        Assert.Equal((ImportFailureReason.Unreachable, 840), (error.Reason, asked));
        Assert.Equal(1000, second.Entries.Count);
        Assert.InRange(plex.Server.Requests.Count(r => r.Host == Metadata), 1000, 1001);
    }

    [Fact]
    public async Task Bad_entries_are_left_out_or_cut_and_the_others_stay()
    {
        var plex = Plex();
        var longTitle = new string('x', 499) + "\U0001F600";
        Title(plex, "m-long", "movie", longTitle, 3_000_000_000, "tmdb://" + new string('1', 257), "imdb://tt\u0007", "tvdb://5", "tvdb://5?lang=en");
        Title(plex, "m-control", "movie", "Mo\u0000or", 2000);
        Title(plex, "m-untitled", "movie", " \u0001 ", 2000);
        Title(plex, "m-season", "season", "Season 1", 2000);
        plex.Answer(Discover, "library/sections/watchlist/all", $$"""
            {"MediaContainer":{"Metadata":[
              {"ratingKey":"m-long","type":"movie","title":"x","watchlistedAt":99999999999999},
              {"ratingKey":"m-control","type":"movie","title":"x"},
              {"ratingKey":"m-untitled","type":"movie","title":"  "},
              {"ratingKey":"m-season","type":"season","title":"x"},
              {"type":"movie","title":"no key"},
              {"ratingKey":"{{new string('k', 513)}}","type":"movie","title":"long key"},
              7,
              {"ratingKey":"m-movie","type":"movie","title":"x"}]} }
            """);

        var read = await ReadAsync(plex, Owner);

        Assert.Equal([new string('x', 499), "Moor", "Moor"], read.Entries.Select(e => e.Title));
        var cut = read.Entries[0];
        Assert.Equal((null, null), (cut.Year, cut.AddedAt));
        Assert.Equal([new ImportExternalId("tvdb", "5")], cut.ExternalIds);
    }

    [Fact]
    public async Task A_title_the_metadata_agent_does_not_know_keeps_what_the_list_says()
    {
        var plex = Plex();
        OwnWatchlist(plex, ("m-gone", "show", null));

        var entry = Assert.Single((await ReadAsync(plex, Owner)).Entries);

        Assert.Equal(("series", "x", null, 0), (entry.Kind, entry.Title, entry.Year, entry.ExternalIds.Count));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ImportFailureReason.Unauthorized)]
    [InlineData(HttpStatusCode.BadGateway, ImportFailureReason.BadResponse)]
    public async Task A_refused_watchlist_is_an_outage_without_the_token_in_it(HttpStatusCode status, ImportFailureReason reason)
    {
        var plex = Plex().Answer(Discover, "library/sections/watchlist/all", JsonSerializer.Serialize(OwnerToken), status);

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => ReadAsync(plex, Owner));

        Assert.Equal(reason, error.Reason);
        Assert.DoesNotContain(OwnerToken, error.ToString(), StringComparison.Ordinal);
    }
}
