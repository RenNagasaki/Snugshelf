using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Import.Plex;
using Snugshelf.Import.Registries;
using Snugshelf.Import.Watchlists;
using static Snugshelf.Import.Tests.Plex.PlexTestKit;

namespace Snugshelf.Import.Tests.Plex;

/// <summary>
/// Watchlists through discover (owner) and the community GraphQL query (friends), GUIDs through metadata.provider, the
/// 429 backoff. Recorded shapes per IMPORT "Unofficial Plex endpoints" (research 2026-12-12), anonymized.
/// </summary>
public sealed class PlexWatchlistTests
{
    private const string OwnerToken = "owner-token";

    private const int PageSize = 100;

    private static readonly ImportConnection Connection = new(PlexFakeServer.Url, OwnerToken);

    private static readonly ImportAccount Owner = new("1", "Owner", null, ImportAccountAccess.Full);

    private static readonly ImportAccount Friend = new("1002", "Friend", null, ImportAccountAccess.Full);

    private static readonly ImportAccount Hidden = new("1003", "Hidden", null, ImportAccountAccess.Full);

    private static readonly CatalogueProviderRegistry Catalogue = TmdbCatalogue();

    private readonly List<TimeSpan> _waits = [];

    private static CatalogueProviderRegistry TmdbCatalogue()
    {
        var registry = new CatalogueProviderRegistry();
        registry.Freeze([new CatalogueProviderInfo(TransitionalCatalogue.TmdbProviderId, null, key => key.All(char.IsAsciiDigit))]);
        return registry;
    }

    private PlexWatchlistSource Source(PlexFakeServer server) =>
        new(new FakeHttpClientFactory(server.CreateHandler()), new PlexGuidCache(new ManualClock()), Retry());

    private PlexRetryPolicy Retry() => new() { Delay = (wait, _) => { _waits.Add(wait); return Task.CompletedTask; } };

    private static PlexFakeServer Server()
    {
        var server = new PlexFakeServer();
        server.On(r => r.Host == "plex.tv" && r.Path == "api/v2/user"
            ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Owner","thumb":"https://plex.tv/users/owner/avatar"}""") : null);
        server.On(r => r.Host == "plex.tv" && r.Path == "api/v2/friends"
            ? new PlexResponse(HttpStatusCode.OK, """[{"id":1002,"uuid":"friend-uuid","title":"Friend","username":"friend","thumb":"https://plex.tv/users/friend/avatar","home":false},{"id":1003,"uuid":"hidden-uuid","title":"Hidden","home":false}]""") : null);
        server.On(r => r.Host == "plex.tv" && r.Path == "api/home/users"
            ? new PlexResponse(HttpStatusCode.OK, """<MediaContainer size="0"></MediaContainer>""", "application/xml") : null);
        Metadata(server, "m-movie", "movie", "Moor", 2001, "tmdb://501", "imdb://tt0000501");
        Metadata(server, "m-show", "show", "Basalt", 2010, "tvdb://9001", "tvdb://9002", "tmdb://902");
        Metadata(server, "m-notmdb", "movie", "Nebel", 1999, "imdb://tt0000777");
        Metadata(server, "m-friend", "movie", "Ufer", 2020, "tmdb://777");
        return server;
    }

    private static void Metadata(PlexFakeServer server, string id, string type, string title, int year, params string[] guids)
    {
        var guidArray = new JsonArray([.. guids.Select(g => (JsonNode)new JsonObject { ["id"] = g })]);
        var body = new JsonObject
        {
            ["MediaContainer"] = new JsonObject
            {
                ["Metadata"] = new JsonArray(new JsonObject { ["ratingKey"] = id, ["type"] = type, ["title"] = title, ["year"] = year, ["Guid"] = guidArray }),
            },
        }.ToJsonString();
        server.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/" + id ? new PlexResponse(HttpStatusCode.OK, body) : null);
    }

    private static void OwnWatchlist(PlexFakeServer server, params (string Id, string Type, long? WatchlistedAt)[] entries)
    {
        var metadata = new JsonArray([.. entries.Select(e => (JsonNode)new JsonObject
        {
            ["ratingKey"] = e.Id, ["type"] = e.Type, ["title"] = "x", ["watchlistedAt"] = e.WatchlistedAt,
        })]);
        var body = new JsonObject { ["MediaContainer"] = new JsonObject { ["Metadata"] = metadata } }.ToJsonString();
        server.On(r => r.Host == "discover.provider.plex.tv" && r.Path == "library/sections/watchlist/all" ? new PlexResponse(HttpStatusCode.OK, body) : null);
    }

    [Fact]
    public async Task The_owner_watchlist_resolves_every_id_and_keeps_the_watchlist_date()
    {
        var server = Server();
        OwnWatchlist(server, ("m-movie", "movie", 1_700_000_000), ("m-show", "show", null));

        var read = ImportSourceMapping.ToCore(await Source(server).ReadAsync(Connection, Owner, Ct));

        Assert.False(read.Private);
        Assert.Equal(2, read.Entries.Count);
        var movie = read.Entries[0];
        Assert.Equal((DiscoverKind.Movie, "Moor", 2001, "tmdb:501"), (movie.Kind, movie.Title, movie.Year, movie.CatalogueId(Catalogue)?.ToString()));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), movie.AddedAt);
        var show = read.Entries[1];
        Assert.Equal(DiscoverKind.Show, show.Kind);
        Assert.Equal(["9001", "9002"], show.ExternalIds.Where(i => i.Provider == "tvdb").Select(i => i.Value));
        Assert.Equal(TransitionalCatalogue.Tmdb("902"), show.CatalogueId(Catalogue));
        Assert.Null(show.AddedAt);
        Assert.All(server.Requests.Where(r => r.Host != PlexFakeServer.Url.Host), r => Assert.Equal(OwnerToken, r.Token));
    }

    [Fact]
    public async Task An_entry_without_a_tmdb_id_is_returned_without_one_for_the_applier_to_skip()
    {
        var server = Server();
        OwnWatchlist(server, ("m-notmdb", "movie", null));

        var read = ImportSourceMapping.ToCore(await Source(server).ReadAsync(Connection, Owner, Ct));

        var entry = Assert.Single(read.Entries);
        Assert.Null(entry.CatalogueId(Catalogue));
        Assert.Equal([new WatchlistExternalId("imdb", "tt0000777")], entry.ExternalIds);
    }

    [Fact]
    public async Task The_owner_watchlist_is_read_page_by_page()
    {
        var server = Server();
        var entries = Enumerable.Range(0, PageSize + 5).Select(i => ("m-movie", "movie", (long?)null)).ToArray();
        OwnWatchlist(server, entries);

        var read = await Source(server).ReadAsync(Connection, Owner, Ct);

        Assert.Equal(PageSize + 5, read.Entries.Count);
        var pages = server.Requests.Where(r => r.Path == "library/sections/watchlist/all").Select(r => r.Start).ToList();
        Assert.Equal([0, PageSize], pages);
        Assert.Single(server.Requests, r => r.Host == "metadata.provider.plex.tv");
    }

    [Fact]
    public async Task A_friend_watchlist_goes_through_graphql_with_the_owner_token_and_the_friend_uuid()
    {
        var server = Server();
        server.On(r => r.Host == "community.plex.tv" && r.Path == "api" && r.Method == "POST" && r.Body!.Contains("\"friend-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, """{"data":{"user":{"watchlist":{"nodes":[{"id":"m-friend","title":"Ufer","type":"MOVIE"}],"pageInfo":{"hasNextPage":false,"endCursor":"c1"}}}}}""")
            : null);

        var read = ImportSourceMapping.ToCore(await Source(server).ReadAsync(Connection, Friend, Ct));

        var entry = Assert.Single(read.Entries);
        Assert.Equal((DiscoverKind.Movie, "Ufer", "tmdb:777"), (entry.Kind, entry.Title, entry.CatalogueId(Catalogue)?.ToString()));
        var call = Assert.Single(server.Requests, r => r.Host == "community.plex.tv");
        Assert.Equal(OwnerToken, call.Token);
    }

    [Fact]
    public async Task A_friend_who_hides_the_watchlist_counts_as_private()
    {
        var server = Server();
        server.On(r => r.Host == "community.plex.tv" && r.Body!.Contains("\"hidden-uuid\"", StringComparison.Ordinal)
            ? new PlexResponse(HttpStatusCode.OK, """{"errors":[{"message":"Forbidden"}],"data":{"user":null}}""") : null);

        var read = await Source(server).ReadAsync(Connection, Hidden, Ct);

        Assert.True(read.Private);
        Assert.Empty(read.Entries);
    }

    [Fact]
    public async Task A_friend_answered_with_403_counts_as_private()
    {
        var server = Server();
        server.On(r => r.Host == "community.plex.tv" ? new PlexResponse(HttpStatusCode.Forbidden, "") : null);

        Assert.True((await Source(server).ReadAsync(Connection, Friend, Ct)).Private);
    }

    [Fact]
    public async Task An_account_unknown_to_plex_tv_counts_as_private_without_a_graphql_call()
    {
        var server = Server();

        var read = await Source(server).ReadAsync(Connection, new ImportAccount("4711", "Gone", null, ImportAccountAccess.Full), Ct);

        Assert.True(read.Private);
        Assert.DoesNotContain(server.Requests, r => r.Host == "community.plex.tv");
    }

    [Fact]
    public async Task Three_429_answers_end_with_rate_limited_after_two_backoff_waits()
    {
        var server = Server();
        server.On(r => r.Host == "discover.provider.plex.tv" ? new PlexResponse(HttpStatusCode.TooManyRequests, "") : null);

        var error = await Assert.ThrowsAsync<SourceUnavailableException>(() => Source(server).ReadAsync(Connection, Owner, Ct));

        Assert.Equal(PlexErrors.RateLimited, error.Code);
        Assert.Equal(3, server.Requests.Count(r => r.Host == "discover.provider.plex.tv"));
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], _waits);
    }

    [Fact]
    public async Task A_429_followed_by_an_answer_is_retried_and_honours_a_shorter_retry_after()
    {
        var server = Server();
        OwnWatchlist(server, ("m-movie", "movie", null));
        var calls = 0;
        server.On(r => r.Host == "discover.provider.plex.tv" && Interlocked.Increment(ref calls) == 1
            ? new PlexResponse(HttpStatusCode.TooManyRequests, "", RetryAfter: TimeSpan.FromSeconds(1)) : null);

        var read = await Source(server).ReadAsync(Connection, Owner, Ct);

        Assert.Single(read.Entries);
        Assert.Equal([TimeSpan.FromSeconds(1)], _waits);
    }

    [Fact]
    public async Task A_resolved_id_is_cached_across_reads()
    {
        var server = Server();
        OwnWatchlist(server, ("m-movie", "movie", null));
        var source = Source(server);

        await source.ReadAsync(Connection, Owner, Ct);
        await source.ReadAsync(Connection, Owner, Ct);

        Assert.Single(server.Requests, r => r.Host == "metadata.provider.plex.tv");
    }

    [Fact]
    public async Task The_account_profile_uses_the_plex_tv_title_and_picture()
    {
        var server = Server();
        var profiles = new PlexAccountProfiles(new FakeHttpClientFactory(server.CreateHandler()), new PlexGuidCache(new ManualClock()), Retry());

        var profile = await profiles.GetAsync(Connection, Friend, Ct);

        Assert.Equal(new ImportAccountProfile("Friend", new Uri("https://plex.tv/users/friend/avatar")), profile);
    }
}
