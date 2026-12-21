using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// TMDB und Bild-Server für die Serien aus <see cref="BenchMedia.WriteShows"/> (<c>Show {n} (2000)</c>): Suche, Details mit
/// Freigabe und Poster, Staffeln mit Poster und Folgen ohne Standbild. Jeder TMDB-Aufruf wartet <see cref="ApiDelay"/>,
/// jeder Bild-Download <see cref="ImageDelay"/> (Plan <c>m1-bench</c>: 300 ms bzw. 200 ms).
/// </summary>
internal sealed class SlowTmdb(TimeSpan apiDelay, TimeSpan imageDelay, int episodesPerSeason) : DelayedHandler
{
    private const int IdOffset = 100_000;

    private static readonly Lazy<byte[]> Poster = new(() => FakeWeb.Png(200, 300, SKColors.SteelBlue));

    private int _downloads;

    public TimeSpan ApiDelay => apiDelay;

    public TimeSpan ImageDelay => imageDelay;

    public int Downloads => Volatile.Read(ref _downloads);

    public int ApiCalls => Calls - Downloads;

    /// <summary>TMDB-Client und Downloader gehen an diesen Handler, ohne Netz.</summary>
    public void Use(IServiceCollection services)
    {
        services.AddSingleton<ITmdbClientProvider>(new FakeTmdbProvider(new TmdbClient(new HttpClient(this), "test-key", new NoDelayTime())));
        services.AddSingleton(new SafeDownloader(this, DownloadLimits.Default));
    }

    protected override TimeSpan DelayFor(HttpRequestMessage request)
    {
        if (IsImage(request))
        {
            Interlocked.Increment(ref _downloads);
            return imageDelay;
        }
        return apiDelay;
    }

    protected override HttpResponseMessage Answer(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        if (IsImage(request))
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Poster.Value) };
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        JsonNode? body = segments switch
        {
            ["3", "search", "tv"] => Search(Query(uri, "query")),
            ["3", "tv", var id] => Show(int.Parse(id, CultureInfo.InvariantCulture)),
            ["3", "tv", var id, "season", var season] => Season(int.Parse(id, CultureInfo.InvariantCulture), int.Parse(season, CultureInfo.InvariantCulture)),
            _ => null,
        };
        return body is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private static bool IsImage(HttpRequestMessage request) => request.RequestUri!.Host.StartsWith("image.", StringComparison.Ordinal);

    private static string? Query(Uri uri, string name) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0] == name)
            .Select(p => Uri.UnescapeDataString(p[1].Replace('+', ' '))).FirstOrDefault();

    private static JsonObject? Search(string? query)
    {
        if (query is null || !query.StartsWith("Show ", StringComparison.Ordinal)
            || !int.TryParse(query.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return new JsonObject { ["results"] = new JsonArray() };
        return new JsonObject
        {
            ["results"] = new JsonArray(new JsonObject { ["id"] = IdOffset + number, ["name"] = query, ["first_air_date"] = "2000-01-01" }),
        };
    }

    private static JsonObject Show(int id) => new()
    {
        ["id"] = id,
        ["name"] = $"Show {id - IdOffset}",
        ["first_air_date"] = "2000-01-01",
        ["overview"] = "Benchmark show.",
        ["poster_path"] = $"/show-{id}.png",
        ["content_ratings"] = new JsonObject
        {
            ["results"] = new JsonArray(
                new JsonObject { ["iso_3166_1"] = "DE", ["rating"] = "12" },
                new JsonObject { ["iso_3166_1"] = "US", ["rating"] = "TV-14" }),
        },
        ["genres"] = new JsonArray(new JsonObject { ["id"] = 18, ["name"] = "Drama" }),
    };

    private JsonObject Season(int id, int season)
    {
        var episodes = new JsonArray();
        for (var e = 1; e <= episodesPerSeason; e++)
            episodes.Add(new JsonObject { ["id"] = (id * 1000L + season) * 1000 + e, ["episode_number"] = e, ["name"] = $"Episode {e}" });
        return new JsonObject { ["name"] = $"Season {season}", ["poster_path"] = $"/season-{id}-{season}.png", ["episodes"] = episodes };
    }
}
