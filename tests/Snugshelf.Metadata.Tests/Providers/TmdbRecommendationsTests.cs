using System.Net;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Tests.Providers;

/// <summary><c>TmdbClient.GetRecommendationsAsync</c> (similar titles, decision 2026-12-16).</summary>
public sealed class TmdbRecommendationsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        return (new TmdbClient(new HttpClient(handler), "v3key", new ImmediateTimeProvider()), handler);
    }

    [Fact]
    public async Task Movie_recommendations_keep_the_tmdb_order_without_adult_other_media_duplicates_and_bad_ids()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/603/recommendations", """
            {"page": 1, "total_pages": 2, "results": [
              {"id": 604, "media_type": "movie", "title": "The Matrix Reloaded"},
              {"id": 77, "media_type": "movie", "title": "Adult", "adult": true},
              {"id": 1399, "media_type": "tv", "name": "A Show"},
              {"id": 605, "title": "No media type"},
              {"id": 604, "media_type": "movie", "title": "The Matrix Reloaded again"},
              {"id": "606", "media_type": "movie", "title": "String id"},
              {"id": 0, "media_type": "movie", "title": "Zero"},
              {"media_type": "movie", "title": "No id"},
              {"id": 9, "media_type": "movie", "adult": false, "title": "Not adult"}]}
            """);

        var ids = await client.GetRecommendationsAsync(DiscoverKind.Movie, "603", "de-DE", Ct);

        Assert.Equal(["604", "605", "9"], ids);
        var request = Assert.Single(handler.Requests).RequestUri!;
        Assert.Equal("/3/movie/603/recommendations", request.AbsolutePath);
        Assert.Equal("?language=de-DE&page=1&api_key=v3key", request.Query);
    }

    [Fact]
    public async Task Show_recommendations_use_the_tv_path_and_drop_movies()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1399/recommendations", """
            {"results": [{"id": 603, "media_type": "movie", "title": "A Movie"}, {"id": 1400, "media_type": "tv", "name": "Next"}]}
            """);

        var ids = await client.GetRecommendationsAsync(DiscoverKind.Show, "1399", "en-US", Ct);

        Assert.Equal(["1400"], ids);
    }

    [Fact]
    public async Task An_unknown_title_is_null_and_an_answer_without_results_is_empty()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/2/recommendations", """{"page": 1}""");

        Assert.Null(await client.GetRecommendationsAsync(DiscoverKind.Movie, "1", "en-US", Ct));
        Assert.Equal([], await client.GetRecommendationsAsync(DiscoverKind.Movie, "2", "en-US", Ct));
    }

    [Fact]
    public async Task A_client_error_of_tmdb_is_unavailable()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/603/recommendations", "{}", HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<TmdbUnavailableException>(() => client.GetRecommendationsAsync(DiscoverKind.Movie, "603", "en-US", Ct));
    }
}
