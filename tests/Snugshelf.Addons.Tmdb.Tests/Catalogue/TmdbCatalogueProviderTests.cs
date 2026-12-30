using System.Net;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbCatalogueProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CatalogueTitleQuery Title(string contentKind, string key) => new() { ContentKind = contentKind, Key = key, Language = "de-DE" };

    [Fact]
    public void The_provider_is_a_singleton_with_the_id_tmdb()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RegistrationTests.RecordingBuilder>();
        CatalogueRegistration.Register(builder);
        var recorder = (RegistrationTests.RecordingBuilder)(object)builder;

        var call = Assert.Single(recorder.Calls);
        Assert.Equal((nameof(IAddonBuilder.AddCatalogueProvider), typeof(TmdbCatalogueProvider), "tmdb"), (call.Method, call.Type, call.Arguments[0]));
        Assert.Equal(
            [(typeof(TmdbAiredSeasons), ServiceLifetime.Singleton), (typeof(TmdbCatalogueProvider), ServiceLifetime.Singleton)],
            recorder.Services.Select(s => (s.ServiceType, s.Lifetime)));
    }

    [Fact]
    public void The_images_come_from_the_metadata_provider()
    {
        ICatalogueProvider provider = new CatalogueFixture().Provider;

        Assert.Null(provider.Images);
        Assert.Equal("attribution", provider.AttributionLabelKey);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("v3key", true)]
    public void It_is_active_only_with_a_key(string key, bool active) => Assert.Equal(active, new CatalogueFixture(key).Provider.IsActive);

    [Theory]
    [InlineData("550", true)]
    [InlineData("123456789012", true)]
    [InlineData("1234567890123", false)]
    [InlineData("0", false)]
    [InlineData("0603", false)]
    [InlineData("abc", false)]
    [InlineData("-1", false)]
    [InlineData("../1", false)]
    [InlineData("603\n", false)]
    [InlineData("\u0661", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Keys_are_positive_numbers_without_a_leading_zero(string? key, bool valid) =>
        Assert.Equal(valid, new CatalogueFixture().Provider.IsValidKey(key!));

    [Fact]
    public async Task A_series_has_its_tvdb_id_the_anime_flag_and_its_seasons()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/tv/37854", """
            {"id":37854,"name":"One Piece","first_air_date":"1999-10-20","overview":"Pirates.","poster_path":"/op.jpg","original_language":"ja",
             "genres":[{"id":16}],"external_ids":{"tvdb_id":81797},
             "seasons":[{"season_number":1,"name":"East Blue","episode_count":61,"air_date":"1999-10-20"},{"season_number":0,"name":"Specials","episode_count":5}]}
            """);

        var title = (await catalogue.Provider.GetTitleAsync(Title("series", "37854"), Ct))!;

        Assert.Equal(new CatalogueTitle("37854", "series", "One Piece", 1999, "Pirates.", "op.jpg"), title.Title);
        Assert.Equal(new Dictionary<string, string> { ["tvdb"] = "81797" }, title.AlternateIds);
        Assert.True(title.IsAnime);
        Assert.Equal([new CatalogueSeason(0, "Specials", 5, null), new CatalogueSeason(1, "East Blue", 61, new DateOnly(1999, 10, 20))], title.Seasons);
    }

    [Fact]
    public async Task A_movie_has_no_alternate_ids_and_an_unknown_title_is_null()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/movie/603", """{"id":603,"title":"The Matrix","release_date":"1999-03-30"}""");

        var title = (await catalogue.Provider.GetTitleAsync(Title("movie", "603"), Ct))!;

        Assert.Equal((new CatalogueTitle("603", "movie", "The Matrix", 1999), 0, 0), (title.Title, title.AlternateIds.Count, title.Seasons.Count));
        Assert.Null(await catalogue.Provider.GetTitleAsync(Title("series", "603"), Ct));
    }

    [Fact]
    public async Task The_details_carry_texts_images_trailers_people_and_the_poster_of_the_language()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/movie/603", """
            {"id":603,"title":"Matrix","original_title":"The Matrix","original_language":"en","release_date":"1999-03-30","tagline":"Free your mind.",
             "overview":"Neo.","genres":[{"id":28,"name":"Action"}],"runtime":136,"vote_average":8.2,"vote_count":10,"poster_path":"/p.jpg","backdrop_path":"/b.jpg",
             "release_dates":{"results":[{"iso_3166_1":"DE","release_dates":[{"certification":"16","type":3}]}]},
             "images":{"backdrops":[{"file_path":"/b1.jpg","width":1920,"height":1080}],"posters":[{"file_path":"/p1.jpg","iso_639_1":"de"}]},
             "videos":{"results":[{"site":"YouTube","type":"Trailer","key":"abcdefghijk","name":"Trailer 1","iso_639_1":"en","official":true,"published_at":"2020-01-02T03:04:05Z"}]},
             "credits":{"cast":[{"id":6384,"name":"Keanu Reeves","character":"Neo","order":0,"profile_path":"/k.jpg"}],"crew":[{"id":9340,"name":"Lana","job":"Director"}]}}
            """);

        var details = (await catalogue.Provider.GetTitleDetailsAsync(
            new CatalogueDetailsQuery { Key = "603", ContentKind = "movie", Language = "de-DE", RatingCountry = "DE", VideoLanguages = ["en", "de", "en"] }, Ct))!;

        Assert.Equal(new CatalogueTitle("603", "movie", "Matrix", 1999, "Neo.", "p1.jpg", 82), details.Title);
        Assert.Equal(("The Matrix", "Free your mind.", 136, "16", 10, false, "b.jpg", "en"),
            (details.OriginalTitle, details.Tagline, details.RuntimeMinutes, details.ContentRating, details.VoteCount, details.Adult, details.BackdropKey, details.OriginalLanguage));
        Assert.Equal(["Action"], details.Genres);
        Assert.Equal([new CatalogueImage("b1.jpg", 1920, 1080)], details.Backdrops);
        Assert.Equal([new CatalogueImage("p1.jpg")], details.Posters);
        Assert.Equal([new CatalogueVideo("abcdefghijk", "Trailer 1", "Trailer", "en", true, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero))], details.Trailers);
        Assert.Equal([new CatalogueCredit("6384", "Keanu Reeves", "actor", "Neo", "k.jpg")], details.Cast);
        Assert.Equal([new CatalogueCredit("9340", "Lana", "director", "Director")], details.Crew);
        Assert.Contains("include_video_language=de,en,null", Uri.UnescapeDataString(Assert.Single(catalogue.Handler.Requests).RequestUri!.Query), StringComparison.Ordinal);
        Assert.Null(await catalogue.Provider.GetTitleDetailsAsync(
            new CatalogueDetailsQuery { Key = "1", ContentKind = "series", Language = "de-DE", RatingCountry = "DE" }, Ct));
    }

    [Fact]
    public async Task A_person_has_a_bio_and_titles_of_both_kinds()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/person/6384", """{"id":6384,"biography":"Actor.","birthday":"1964-09-02","place_of_birth":"Beirut","known_for_department":"Acting"}""")
            .On("/3/person/6384/combined_credits", """
            {"cast":[{"id":603,"media_type":"movie","title":"The Matrix","release_date":"1999-03-30","poster_path":"/p.jpg"},
                     {"id":5,"media_type":"tv","name":"Show","first_air_date":"2010-01-01"}]}
            """);

        Assert.Equal(
            new CataloguePerson { Key = "6384", Biography = "Actor.", BirthDate = new DateOnly(1964, 9, 2), BirthPlace = "Beirut", KnownFor = "Acting" },
            await catalogue.Provider.GetPersonAsync("6384", "de-DE", Ct));
        Assert.Equal(
            [new CatalogueTitle("5", "series", "Show", 2010), new CatalogueTitle("603", "movie", "The Matrix", 1999, null, "p.jpg")],
            await catalogue.Provider.GetPersonTitlesAsync("6384", "de-DE", Ct));
        Assert.Null(await catalogue.Provider.GetPersonAsync("1", "de-DE", Ct));
        Assert.Null(await catalogue.Provider.GetPersonTitlesAsync("1", "de-DE", Ct));
    }

    [Fact]
    public async Task Similar_titles_come_as_keys_and_an_exact_search_as_a_title()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/movie/603/recommendations", """{"results":[{"id":604,"media_type":"movie"},{"id":605,"media_type":"movie"}]}""")
            .On("/3/search/movie", """{"results":[{"id":603,"title":"The Matrix","release_date":"1999-03-30"}]}""");

        Assert.Equal(["604", "605"], await catalogue.Provider.GetSimilarAsync(Title("movie", "603"), Ct));
        Assert.Null(await catalogue.Provider.GetSimilarAsync(Title("series", "603"), Ct));
        var search = new CatalogueExactSearch { ContentKind = "movie", Title = "the matrix", Year = 1999, Language = "en-US" };
        Assert.Equal(new CatalogueTitle("603", "movie", "The Matrix", 1999), await catalogue.Provider.SearchExactAsync(search, Ct));
        Assert.Null(await catalogue.Provider.SearchExactAsync(search with { Year = 2000 }, Ct));
    }

    [Theory]
    [InlineData("title", 4.5)]
    [InlineData("details", 4.5)]
    [InlineData("person", 4.5)]
    [InlineData("person titles", 4.5)]
    [InlineData("similar", 4.5)]
    [InlineData("exact", 4.5)]
    [InlineData("aired", 9)]
    public async Task A_silent_tmdb_ends_a_call_with_the_budget_of_its_kind(string what, double seconds)
    {
        var silent = new SilentHandler();
        var catalogue = new CatalogueFixture(handler: silent);
        var provider = catalogue.Provider;

        Task call = what switch
        {
            "title" => provider.GetTitleAsync(Title("movie", "603"), Ct),
            "details" => provider.GetTitleDetailsAsync(new CatalogueDetailsQuery { Key = "603", ContentKind = "movie", Language = "en-US", RatingCountry = "US" }, Ct),
            "person" => provider.GetPersonAsync("1", "en-US", Ct),
            "person titles" => provider.GetPersonTitlesAsync("1", "en-US", Ct),
            "similar" => provider.GetSimilarAsync(Title("movie", "603"), Ct),
            "exact" => provider.SearchExactAsync(new CatalogueExactSearch { ContentKind = "movie", Title = "x", Year = 1999, Language = "en-US" }, Ct),
            _ => provider.GetAiredEpisodesAsync(new CatalogueAiredQuery { Key = "1", From = DateOnly.MinValue, To = DateOnly.MaxValue }, Ct),
        };
        await silent.NextRequestAsync(Ct);
        catalogue.Clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        Assert.False(call.IsCompleted);
        catalogue.Clock.Advance(TimeSpan.FromMilliseconds(1));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => call);
    }

    [Fact]
    public async Task An_outage_names_no_address_and_has_no_inner_exception()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/movie/603", "", HttpStatusCode.Unauthorized);

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => catalogue.Provider.GetTitleAsync(Title("movie", "603"), Ct));

        Assert.Equal(("TMDB answered 401.", null), (failure.Message, failure.InnerException));
    }
}
