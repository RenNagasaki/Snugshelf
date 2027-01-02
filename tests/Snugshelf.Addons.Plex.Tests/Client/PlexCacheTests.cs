using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexCacheTests
{
    private static readonly ImportConnection Connection = new(PlexFixture.Server, PlexFixture.Token);

    private static readonly Dictionary<string, string> Values = new() { ["1001"] = "synthetic-home-token-1001" };

    [Fact]
    public void Account_tokens_and_indexes_live_one_hour()
    {
        var plex = new PlexFixture();
        plex.Connections.SetAccountTokens(Connection, Values);
        plex.Connections.SetIndex(Connection, "1", Values);

        plex.Clock.Advance(TimeSpan.FromHours(1) - TimeSpan.FromSeconds(1));
        Assert.Same(Values, plex.Connections.AccountTokens(Connection));
        Assert.Same(Values, plex.Connections.Index(Connection, "1"));
        plex.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(plex.Connections.AccountTokens(Connection));
        Assert.Null(plex.Connections.Index(Connection, "1"));
    }

    [Fact]
    public void Another_owner_token_or_library_never_shares_an_entry()
    {
        var plex = new PlexFixture();
        plex.Connections.SetAccountTokens(Connection, Values);
        plex.Connections.SetIndex(Connection, "1", Values);

        Assert.Null(plex.Connections.AccountTokens(Connection with { Token = "other-owner" }));
        Assert.Null(plex.Connections.Index(Connection with { Token = "other-owner" }, "1"));
        Assert.Null(plex.Connections.Index(Connection, "2"));
        Assert.Same(Values, plex.Connections.AccountTokens(Connection with { Url = new Uri("http://plex.example.org:32400") }));
    }

    [Fact]
    public void Cleared_account_tokens_are_gone_and_the_index_stays()
    {
        var plex = new PlexFixture();
        plex.Connections.SetAccountTokens(Connection, Values);
        plex.Connections.SetIndex(Connection, "1", Values);

        plex.Connections.ClearAccountTokens(Connection);

        Assert.Null(plex.Connections.AccountTokens(Connection));
        Assert.Same(Values, plex.Connections.Index(Connection, "1"));
    }

    [Fact]
    public void The_key_of_a_connection_holds_a_hash_and_not_the_token() =>
        Assert.Matches("^http://plex\\.example\\.org:32400\\|[0-9A-F]{64}$", PlexConnectionCache.KeyOf(Connection));

    [Fact]
    public void A_resolved_title_is_kept_for_a_day()
    {
        var plex = new PlexFixture();
        var entry = new PlexGuidCache.Entry("movie", "Moor", 2001, [new ImportExternalId("tmdb", "501")]);
        plex.Guids.Set("m1", entry);

        plex.Clock.Advance(TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1));
        Assert.Same(entry, plex.Guids.TryGet("m1"));
        Assert.Null(plex.Guids.TryGet("m2"));
        plex.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(plex.Guids.TryGet("m1"));
    }

    [Fact]
    public void A_full_cache_starts_over_with_the_new_entry()
    {
        var plex = new PlexFixture();
        var entry = new PlexGuidCache.Entry("movie", "Moor", null, []);
        for (var i = 0; i < PlexGuidCache.MaxEntries; i++)
            plex.Guids.Set("m" + i, entry);
        Assert.Same(entry, plex.Guids.TryGet("m0"));

        plex.Guids.Set("new", entry);

        Assert.Null(plex.Guids.TryGet("m0"));
        Assert.Same(entry, plex.Guids.TryGet("new"));
    }
}
