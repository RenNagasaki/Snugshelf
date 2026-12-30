using System.Net;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbMetadataProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MetadataQuery Query(string kind, string? ownKey = null, Dictionary<string, string>? known = null) => new()
    {
        Kind = kind,
        Title = "The Matrix",
        Year = 1999,
        Language = "en-US",
        RatingCountry = "US",
        OwnKey = ownKey,
        KnownIds = known ?? [],
    };

    private static MetadataSeasonQuery Season(string ordering) =>
        new() { SeriesKey = "1399", SeasonNumber = 1, Ordering = ordering, Language = "en-US", RatingCountry = "US" };

    [Fact]
    public void The_fixed_members_are_those_of_the_stored_data()
    {
        var tmdb = new TmdbFixture();
        IMetadataProvider provider = tmdb.Provider;

        Assert.Equal(["movie", "show"], provider.Kinds);
        Assert.Equal(["tmdb", "imdb", "tvdb"], provider.IdentityKeys);
        Assert.Equal([new MetadataOrdering("aired", "aired")], provider.Orderings);
        Assert.Equal((true, false, null), (provider.SupportsSearch, provider.ReadsFiles, provider.KeyOwner));
        Assert.Same(tmdb.Images, provider.Images);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("v3key", true)]
    public void It_is_active_only_with_a_key(string key, bool active) => Assert.Equal(active, new TmdbFixture(key).Provider.IsActive);

    [Theory]
    [InlineData("tmdb", "603", true)]
    [InlineData("tmdb", "1234567890123", false)]
    [InlineData("tmdb", "tt1", false)]
    [InlineData("tmdb", "603\n", false)]
    [InlineData("tvdb", "81797", true)]
    [InlineData("tvdb", "", false)]
    [InlineData("imdb", "tt0133093", true)]
    [InlineData("imdb", "tt1234", false)]
    [InlineData("imdb", "0133093", false)]
    [InlineData("other", "603", false)]
    public void Ids_follow_the_rule_of_their_key(string key, string value, bool valid) =>
        Assert.Equal(valid, new TmdbFixture().Provider.IsValidId(key, value));

    [Fact]
    public async Task The_match_takes_a_known_id_before_the_title_and_imdb_before_tvdb()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/find/tt0133093", """{"movie_results":[{"id":603}]}""").On("/3/find/77", """{"movie_results":[{"id":9}]}""");

        Assert.Equal(new MetadataMatch("603", false),
            await tmdb.Provider.MatchAsync(Query("movie", known: new() { ["tvdb"] = "77", ["imdb"] = "tt0133093" }), Ct));
        Assert.Equal(new MetadataMatch("9", false), await tmdb.Provider.MatchAsync(Query("movie", known: new() { ["tvdb"] = "77" }), Ct));
    }

    [Fact]
    public async Task The_match_searches_when_no_known_id_is_found()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/find/tt9999999", """{"movie_results":[]}""")
            .On("/3/search/movie", """{"results":[{"id":603,"title":"The Matrix","release_date":"1999-03-30"}]}""");

        Assert.Equal(new MetadataMatch("603", true), await tmdb.Provider.MatchAsync(Query("movie", known: new() { ["imdb"] = "tt9999999" }), Ct));
        Assert.Null(await tmdb.Provider.MatchAsync(Query("show"), Ct));
    }

    [Fact]
    public async Task The_data_of_a_show_is_asked_by_its_own_key()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/tv/1399", """
            {"id":1399,"name":"Thrones","status":"Ended","first_air_date":"2011-04-17","external_ids":{"imdb_id":"tt0944947","tvdb_id":121361},
             "content_ratings":{"results":[{"iso_3166_1":"US","rating":"TV-MA"}]}}
            """);

        var result = (await tmdb.Provider.GetAsync(Query("show", "1399"), Ct))!;

        Assert.Equal(("Thrones", 2011, "ended", "US:TV-MA"), (result.Title, result.Year, result.SeriesStatus, result.ContentRating));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "1399", ["imdb"] = "tt0944947", ["tvdb"] = "121361" }, result.ExternalIds);
    }

    [Theory]
    [InlineData("movie", null)]
    [InlineData("season", "1")]
    [InlineData("episode", "1")]
    public async Task Without_an_own_key_or_for_another_kind_there_is_no_data_and_no_request(string kind, string? ownKey)
    {
        var tmdb = new TmdbFixture();

        Assert.Null(await tmdb.Provider.GetAsync(Query(kind, ownKey), Ct));
        Assert.Empty(tmdb.Handler.Requests);
    }

    [Fact]
    public async Task A_season_numbers_its_episodes_with_ids_credits_and_the_thumb()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/tv/1399/season/1", """
            {"name":"Season 1","overview":"First.","air_date":"2011-04-17","poster_path":"/s1.jpg","episodes":[
              {"id":63056,"episode_number":1,"name":"Winter Is Coming","overview":"Ned.","air_date":"2011-04-17","runtime":62,"still_path":"/e1.jpg","vote_average":8.1,"vote_count":5,
               "guest_stars":[{"id":2,"name":"Second","order":5},{"id":1,"name":"First","character":"Guest","order":1,"profile_path":"/g.jpg"}],
               "crew":[{"id":3,"name":"Tim","job":"Director"},{"id":4,"name":"Cook","job":"Catering"}]},
              {"id":63057,"name":"No number"}]}
            """);

        var season = (await tmdb.Provider.GetSeasonAsync(Season("aired"), Ct))!;

        Assert.Equal(("Season 1", "First.", 2011), (season.Season.Title, season.Season.Summary, season.Season.Year));
        Assert.Equal(new MetadataImage("poster", url: new Uri("https://image.tmdb.org/t/p/original/s1.jpg")), Assert.Single(season.Season.Images));
        var episode = Assert.Single(season.Episodes);
        Assert.Equal((1, 1), (episode.SeasonNumber, episode.EpisodeNumber));
        Assert.Equal(("Winter Is Coming", 1, 1, 81, TimeSpan.FromMinutes(62)),
            (episode.Data.Title, episode.Data.SeasonNumber, episode.Data.EpisodeNumber, episode.Data.Rating, episode.Data.Runtime));
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "63056" }, episode.Data.ExternalIds);
        Assert.Equal(new MetadataImage("thumb", url: new Uri("https://image.tmdb.org/t/p/original/e1.jpg")), Assert.Single(episode.Data.Images));
        Assert.Equal(
            [
                new MetadataCredit("First", "actor", "Guest", 0, "1", "g.jpg"),
                new MetadataCredit("Second", "actor", null, 1, "2"),
                new MetadataCredit("Tim", "director", "Director", 2, "3"),
            ],
            episode.Data.Credits);
    }

    [Fact]
    public async Task Another_ordering_and_an_unknown_season_are_null()
    {
        var tmdb = new TmdbFixture();

        Assert.Null(await tmdb.Provider.GetSeasonAsync(Season("dvd"), Ct));
        Assert.Empty(tmdb.Handler.Requests);
        Assert.Null(await tmdb.Provider.GetSeasonAsync(Season("aired"), Ct));
        Assert.Single(tmdb.Handler.Requests);
    }

    [Fact]
    public async Task Candidates_stop_at_the_limit_and_name_their_poster_by_key()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/search/tv", """
            {"results":[{"id":1,"name":"One","original_name":"Uno","first_air_date":"2001-01-01","overview":"A.","poster_path":"/one.jpg"},{"id":2,"name":"Two"},{"id":3,"name":"Three"}]}
            """);

        var found = await tmdb.Provider.SearchAsync(new MetadataSearch { Kind = "show", Text = "o", Language = "en-US", Limit = 2 }, Ct);

        Assert.Equal([new MetadataCandidate("1", "One", "Uno", 2001, "A.", "one.jpg"), new MetadataCandidate("2", "Two", null, null, null)], found);
    }

    [Fact]
    public async Task A_silent_tmdb_ends_a_search_after_its_4_5_seconds()
    {
        var silent = new SilentHandler();
        var tmdb = new TmdbFixture(handler: silent);

        var search = tmdb.Provider.SearchAsync(new MetadataSearch { Kind = "movie", Text = "x", Language = "en-US" }, Ct);
        await silent.NextRequestAsync(Ct);
        tmdb.Clock.Advance(TimeSpan.FromSeconds(4.5));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => search);
    }

    [Theory]
    [InlineData("match")]
    [InlineData("data")]
    [InlineData("season")]
    public async Task A_silent_tmdb_ends_a_refresh_call_after_28_seconds_in_the_second_try(string what)
    {
        var silent = new SilentHandler();
        var tmdb = new TmdbFixture(handler: silent);

        Task call = what switch
        {
            "match" => tmdb.Provider.MatchAsync(Query("movie"), Ct),
            "data" => tmdb.Provider.GetAsync(Query("movie", "603"), Ct),
            _ => tmdb.Provider.GetSeasonAsync(Season("aired"), Ct),
        };
        await silent.NextRequestAsync(Ct);
        tmdb.Clock.Advance(TmdbClient.TryLimit);
        await silent.NextRequestAsync(Ct);
        tmdb.Clock.Advance(TimeSpan.FromSeconds(12.9));
        Assert.False(call.IsCompleted);
        tmdb.Clock.Advance(TimeSpan.FromSeconds(0.1));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => call);
    }

    [Fact]
    public async Task An_outage_passes_as_the_exception_of_the_contract()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/movie/603", "", HttpStatusCode.BadGateway);

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Provider.GetAsync(Query("movie", "603"), Ct));
    }
}
