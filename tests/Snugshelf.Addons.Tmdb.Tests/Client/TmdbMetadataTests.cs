using Snugshelf.Addons.Abstractions.Metadata;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbMetadataTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create(string key = "v3key")
    {
        var tmdb = new TmdbFixture(key);
        return (tmdb.Client, tmdb.Handler);
    }

    [Fact]
    public async Task Search_takes_the_exact_title_within_a_year()
    {
        var (client, handler) = Create();
        handler.On("/3/search/movie", """
            {"results":[{"id":1,"title":"The Matrix Reloaded","release_date":"2003-05-15"},
                        {"id":603,"title":"The Matrix","release_date":"1999-03-30"}]}
            """);

        Assert.Equal("603", await client.SearchAsync(false, "the matrix", 1999, "en-US", Ct));
        Assert.Contains("api_key=v3key", handler.Requests[0].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_without_year_takes_the_first_exact_title_in_tmdb_order()
    {
        var (client, handler) = Create();
        handler.On("/3/search/tv", """
            {"results":[{"id":5,"name":"Doctor Who Confidential","first_air_date":"2005-03-26"},
                        {"id":1,"name":"Doctor Who","first_air_date":"1963-11-23"},{"id":57243,"name":"Doctor Who","first_air_date":"2005-03-26"}]}
            """);

        Assert.Equal("1", await client.SearchAsync(true, "Doctor Who", null, "en-US", Ct));
        Assert.Equal("57243", await client.SearchAsync(true, "Doctor Who", 2005, "en-US", Ct));
    }

    [Theory]
    [InlineData("Mushoku Tensei", null, "11")]
    [InlineData("Mushoku Tensei: Jobless Reincarnation Season 2", null, null)]
    [InlineData("The Matrix", 2010, "11")]
    [InlineData("Shingeki", null, "11")]
    [InlineData("Something Else", null, null)]
    [InlineData("Tensei Mushoku", null, null)]
    public async Task Search_takes_a_single_related_title_but_never_an_unrelated_one(string query, int? year, string? expected)
    {
        var (client, handler) = Create();
        handler.On("/3/search/tv", """
            {"results":[{"id":11,"name":"Mushoku Tensei: Jobless Reincarnation","original_name":"Shingeki no Kyojin? The Matrix","first_air_date":"2021-01-11"}]}
            """);

        Assert.Equal(expected, await client.SearchAsync(true, query, year, "en-US", Ct));
    }

    [Fact]
    public async Task Search_prefers_the_year_then_the_exact_title_then_tmdb_order()
    {
        var (client, handler) = Create();
        handler.On("/3/search/tv", """
            {"results":[{"id":1,"name":"Taboo","first_air_date":"1990-01-01"},
                        {"id":2,"name":"Taboo Tales","first_air_date":"2016-05-01"},
                        {"id":3,"name":"Taboo Nights","first_air_date":"2017-02-01"},
                        {"id":4,"name":"Taboo","first_air_date":"2017-01-07"}]}
            """);

        Assert.Equal("4", await client.SearchAsync(true, "Taboo", 2017, "en-US", Ct));
        Assert.Equal("2", await client.SearchAsync(true, "Taboo", 2015, "en-US", Ct));
        Assert.Equal("1", await client.SearchAsync(true, "Taboo", 1950, "en-US", Ct));
        Assert.Equal("1", await client.SearchAsync(true, "Taboo", null, "en-US", Ct));
    }

    [Fact]
    public async Task Search_without_results_or_with_an_empty_title_finds_nothing()
    {
        var (client, handler) = Create();
        handler.On("/3/search/movie", """{"results":[{"id":1,"title":"","release_date":"2020-01-01"}]}""");

        Assert.Null(await client.SearchAsync(false, "Alien", null, "en-US", Ct));
        Assert.Null(await client.SearchAsync(false, "!!!", null, "en-US", Ct));
    }

    [Fact]
    public async Task Movie_details_map_to_a_record()
    {
        var (client, handler) = Create("eyJhbGciOiJIUzI1NiJ9.token");
        handler.On("/3/movie/603", """
            {"id":603,"title":"Matrix","original_title":"The Matrix","overview":"Neo.","release_date":"1999-03-30","runtime":136,
             "vote_average":8.2,"vote_count":20000,"imdb_id":"tt0133093","poster_path":"/p.jpg","backdrop_path":"/b.jpg",
             "genres":[{"id":28,"name":"Action"}],"belongs_to_collection":{"id":2344,"name":"Matrix Collection"},
             "keywords":{"keywords":[{"id":1,"name":"dystopia"}]},
             "credits":{"cast":[{"id":6384,"name":"Keanu Reeves","character":"Neo","profile_path":"/keanu.jpg"}],"crew":[{"id":9340,"name":"Lana Wachowski","job":"Director","profile_path":"/../lana.jpg"},{"id":1,"name":"Grip","job":"Grip"}]},
             "release_dates":{"results":[{"iso_3166_1":"US","release_dates":[{"certification":"R"}]},{"iso_3166_1":"DE","release_dates":[{"certification":""},{"certification":"16"}]}]},
             "external_ids":{"imdb_id":"tt0133093"}}
            """);

        var record = await client.GetAsync(false, "603", "de-DE", "DE", Ct);

        Assert.NotNull(record);
        Assert.Equal("Matrix", record.Title);
        Assert.Equal("The Matrix", record.OriginalTitle);
        Assert.Equal(82, record.Rating);
        Assert.Equal("DE:16", record.ContentRating);
        Assert.Equal(TimeSpan.FromMinutes(136), record.Runtime);
        Assert.Equal(["Action"], record.Genres);
        Assert.Equal(["dystopia"], record.Tags);
        Assert.Equal(new MetadataCollection("Matrix Collection", "2344"), record.Collection);
        Assert.Equal(new Dictionary<string, string> { ["tmdb"] = "603", ["imdb"] = "tt0133093" }, record.ExternalIds);
        Assert.Equal(
            [new MetadataCredit("Keanu Reeves", MetadataCreditKinds.Actor, "Neo", 0, "6384", "keanu.jpg"),
                new MetadataCredit("Lana Wachowski", MetadataCreditKinds.Director, "Director", 1, "9340")],
            record.Credits);
        Assert.Equal(["https://image.tmdb.org/t/p/original/p.jpg", "https://image.tmdb.org/t/p/original/b.jpg"], record.Images.Select(i => i.Url!.AbsoluteUri));
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization!.Scheme);
        Assert.DoesNotContain("api_key", handler.Requests[0].RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Season_lists_its_episodes()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1399/season/1", """
            {"name":"Season 1","poster_path":"/s1.jpg","episodes":[{"id":63056,"episode_number":1,"name":"Winter Is Coming","air_date":"2011-04-17","still_path":"/e1.jpg"},
                                                                  {"id":63057,"episode_number":2,"name":"The Kingsroad"}]}
            """);

        var season = await client.GetSeasonAsync("1399", 1, "en-US", Ct);

        Assert.NotNull(season);
        Assert.Equal(MetadataImageKinds.Poster, Assert.Single(season.Season.Images).Kind);
        Assert.Equal(["63056", "63057"], season.Episodes.Select(e => e.Data.ExternalIds["tmdb"]));
        Assert.Equal("Winter Is Coming", season.Episodes[0].Data.Title);
        Assert.Equal(MetadataImageKinds.Thumb, Assert.Single(season.Episodes[0].Data.Images).Kind);
    }

    [Theory]
    [InlineData("Returning Series", MetadataSeriesStatuses.Continuing)]
    [InlineData("In Production", MetadataSeriesStatuses.Continuing)]
    [InlineData("Ended", MetadataSeriesStatuses.Ended)]
    [InlineData("Canceled", MetadataSeriesStatuses.Ended)]
    [InlineData("Planned", null)]
    [InlineData(null, null)]
    public void Series_status_maps_tmdb_text(string? status, string? expected) =>
        Assert.Equal(expected, TmdbClient.SeriesStatusOf(status));

    [Fact]
    public async Task Show_details_carry_the_series_status_movies_none()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1399", """{"id":1399,"name":"Thrones","status":"Ended"}""").On("/3/movie/1", """{"id":1,"title":"Ok","status":"Released"}""");

        Assert.Equal(MetadataSeriesStatuses.Ended, (await client.GetAsync(true, "1399", "en-US", "US", Ct))!.SeriesStatus);
        Assert.Null((await client.GetAsync(false, "1", "en-US", "US", Ct))!.SeriesStatus);
    }

    [Theory]
    [InlineData("\"ja\"", "ja")]
    [InlineData("\"DE\"", "de")]
    [InlineData("\"xx\"", null)]
    [InlineData("\"cn\"", null)]
    [InlineData("\"jpn\"", null)]
    [InlineData("\"\"", null)]
    [InlineData("null", null)]
    public async Task Details_carry_the_original_language_as_iso_639_1_never_as_an_external_id(string value, string? expected)
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1", $$"""{"id":1,"name":"Ranma","original_language":{{value}}}""");

        var record = (await client.GetAsync(true, "1", "en-US", "US", Ct))!;

        Assert.Equal(expected, record.OriginalLanguage);
        Assert.Equal(["tmdb"], record.ExternalIds.Keys);
    }

    [Fact]
    public async Task Details_without_an_original_language_leave_it_unknown()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/1", """{"id":1,"title":"Ok"}""");

        Assert.Null((await client.GetAsync(false, "1", "en-US", "US", Ct))!.OriginalLanguage);
    }

    [Fact]
    public async Task Find_maps_imdb_to_tmdb()
    {
        var (client, handler) = Create();
        handler.On("/3/find/tt0133093", """{"movie_results":[{"id":603}],"tv_results":[]}""");

        Assert.Equal("603", await client.FindAsync(false, "imdb", "tt0133093", Ct));
        Assert.Null(await client.FindAsync(true, "imdb", "tt0133093", Ct));
    }

    [Theory]
    [InlineData("The Matrix", "thematrix")]
    [InlineData("Am\u00e9lie", "amelie")]
    [InlineData("Marvel's Agents of S.H.I.E.L.D.", "marvelsagentsofshield")]
    public void Titles_normalize(string title, string expected) => Assert.Equal(expected, TmdbClient.Normalize(title));
}
