using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>List pages, persons, person titles and the exact search on canned answers.</summary>
public sealed class TmdbListTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create()
    {
        var tmdb = new TmdbFixture();
        return (tmdb.Client, tmdb.Handler);
    }

    [Fact]
    public async Task A_page_keeps_titled_entries_without_adult_ones_and_at_most_500_pages()
    {
        var (client, handler) = Create();
        handler.On("/3/trending/movie/week", """
            {"page":2,"total_pages":900,"results":[
              {"id":603,"title":"The Matrix","release_date":"1999-03-30","overview":"Neo.","poster_path":"/p.jpg","vote_average":8.2,"vote_count":10},
              {"id":2,"title":"Adult","adult":true},{"id":3,"title":" "},{"title":"No id"},
              {"id":4,"title":"Plain","release_date":"","poster_path":"/../x.jpg","vote_average":5.0,"vote_count":0}]}
            """);

        var page = await client.DiscoverAsync(DiscoverCategory.Movies, DiscoverList.Trending, CatalogueContentKinds.Series, 2, "de-DE", "DE", "UTC", Ct);

        Assert.Equal(
            [new TmdbDiscoverItem("movie", "603", "The Matrix", 1999, "Neo.", "/p.jpg", 82), new TmdbDiscoverItem("movie", "4", "Plain", null, null, null, null)],
            page.Items);
        Assert.Equal((2, 500), (page.Page, page.TotalPages));
        Assert.Equal("?language=de-DE&page=2&api_key=v3key", Assert.Single(handler.Requests).RequestUri!.Query);
    }

    [Fact]
    public async Task Airing_today_of_anime_asks_for_the_day_of_the_zone()
    {
        var (client, handler) = Create();
        handler.On("/3/discover/tv", """{"results":[{"id":1,"name":"Anime"}],"total_pages":1}""");

        var page = await client.DiscoverAsync(
            DiscoverCategory.Anime, DiscoverList.AiringToday, CatalogueContentKinds.Series, 1, "en-US", "US", "Pacific/Kiritimati", Ct);

        Assert.Equal("1", Assert.Single(page.Items).TmdbId);
        Assert.Contains("&air_date.gte=2026-12-30&air_date.lte=2026-12-30&timezone=Pacific%2FKiritimati&",
            Assert.Single(handler.Requests).RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_list_the_kind_has_not_is_empty_and_asks_nothing()
    {
        var (client, handler) = Create();

        var page = await client.DiscoverAsync(DiscoverCategory.Movies, DiscoverList.OnTheAir, CatalogueContentKinds.Movie, 1, "en-US", "US", "UTC", Ct);

        Assert.Equal((0, 0), (page.Items.Count, page.TotalPages));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_person_without_a_biography_in_the_language_gets_the_english_one()
    {
        var (client, handler) = Create();
        handler.On("/3/person/6384", """{"id":6384,"biography":"","birthday":"1964-09-02","deathday":null,"place_of_birth":"Beirut","known_for_department":"Acting"}""")
            .On("/3/person/6384", """{"id":6384,"biography":"Canadian actor."}""");

        Assert.Equal(new TmdbPerson("Canadian actor.", new DateOnly(1964, 9, 2), null, "Beirut", "Acting"), await client.GetPersonAsync("6384", "de-DE", Ct));
        Assert.Equal(["?language=de-DE&api_key=v3key", "?language=en-US&api_key=v3key"], handler.Requests.Select(r => r.RequestUri!.Query));
        Assert.Null(await client.GetPersonAsync("1", "de-DE", Ct));
    }

    [Fact]
    public async Task Person_titles_are_cast_directing_and_writing_newest_first_without_talk_shows_and_duplicates()
    {
        var (client, handler) = Create();
        handler.On("/3/person/1/combined_credits", """
            {"cast":[{"id":10,"media_type":"movie","title":"Old","release_date":"1999-01-01"},
                     {"id":11,"media_type":"tv","name":"Late Night","genre_ids":[10767],"first_air_date":"2020-01-01"},
                     {"id":12,"media_type":"tv","name":"News","genre_ids":[10763]},
                     {"id":13,"media_type":"movie","title":"Undated"},
                     {"id":14,"media_type":"movie","title":"Adult","adult":true},
                     {"id":10,"media_type":"tv","name":"Same id","genre_ids":[18],"first_air_date":"2010-01-01"}],
             "crew":[{"id":10,"media_type":"movie","title":"Old","department":"Directing","release_date":"1999-01-01"},
                     {"id":15,"media_type":"movie","title":"Written","department":"Writing","release_date":"2015-01-01"},
                     {"id":16,"media_type":"movie","title":"Produced","department":"Production","release_date":"2016-01-01"}]}
            """);

        var titles = await client.GetPersonTitlesAsync("1", "en-US", Ct);

        Assert.Equal([("movie", "15"), ("series", "10"), ("movie", "10"), ("movie", "13")], titles!.Select(t => (t.ContentKind, t.TmdbId)));
        Assert.Null(await client.GetPersonTitlesAsync("2", "en-US", Ct));
    }

    [Fact]
    public async Task Exact_search_needs_the_same_title_and_the_same_year()
    {
        var (client, handler) = Create();
        handler.On("/3/search/tv", """
            {"results":[{"id":1,"name":"Frieren","first_air_date":"2022-01-01"},{"id":2,"name":"Frieren: Beyond","first_air_date":"2023-01-01"},
                        {"id":3,"name":"Frieren!","first_air_date":"2023-09-29","poster_path":"/f.jpg","overview":"Elf."}]}
            """);

        Assert.Equal(new TmdbDiscoverItem("series", "3", "Frieren!", 2023, "Elf.", "/f.jpg", null),
            await client.SearchExactAsync(CatalogueContentKinds.Series, "FRIEREN", 2023, "en-US", Ct));
        Assert.Null(await client.SearchExactAsync(CatalogueContentKinds.Series, "Frieren", 2024, "en-US", Ct));
        Assert.Null(await client.SearchExactAsync(CatalogueContentKinds.Series, "!!!", 2023, "en-US", Ct));
    }

    [Fact]
    public async Task One_title_comes_as_a_list_entry_and_404_is_null()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/5", """{"id":5,"name":"Show","first_air_date":"2001-02-03","poster_path":"/s.jpg","vote_average":7.6,"vote_count":3}""");

        Assert.Equal(new TmdbDiscoverItem("series", "5", "Show", 2001, null, "/s.jpg", 76),
            await client.GetDiscoverItemAsync(CatalogueContentKinds.Series, "5", "en-US", Ct));
        Assert.Null(await client.GetDiscoverItemAsync(CatalogueContentKinds.Movie, "5", "en-US", Ct));
    }
}
