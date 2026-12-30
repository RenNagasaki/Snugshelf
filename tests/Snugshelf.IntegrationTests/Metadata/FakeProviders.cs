using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Addons;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.Metadata.Http;
using Snugshelf.Tests.Shared.FirstParty;

namespace Snugshelf.IntegrationTests.Metadata;

/// <summary>Antwortet je Pfad mit festem Inhalt (TMDB-API und Bild-Server im Test). Unbekannte Pfade → 404.</summary>
internal sealed class FakeWeb : HttpMessageHandler
{
    private readonly Dictionary<string, (HttpStatusCode Status, byte[] Body, string? ContentType)> _routes = new(StringComparer.Ordinal);

    public int Calls { get; private set; }

    private readonly List<string> _requests = [];

    /// <summary>Path and query of every request, in order.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_routes)
                return [.. _requests];
        }
    }

    /// <summary>Alle Antworten 503 (TMDB nicht erreichbar).</summary>
    public bool Down { get; set; }

    public FakeWeb Json(string path, string body) => Set(path, HttpStatusCode.OK, System.Text.Encoding.UTF8.GetBytes(body));

    public FakeWeb Bytes(string path, byte[] body, string? contentType = null) => Set(path, HttpStatusCode.OK, body, contentType);

    private readonly List<(string Path, string Query, byte[] Body)> _queryRoutes = [];

    /// <summary>Antwort nur, wenn die unescapte Query <paramref name="query"/> enthält, vor den Routen ohne Query (Suche nach Titel).</summary>
    public FakeWeb JsonFor(string path, string query, string body)
    {
        lock (_routes)
        {
            _queryRoutes.RemoveAll(r => r.Path == path && r.Query == query);
            _queryRoutes.Add((path, query, System.Text.Encoding.UTF8.GetBytes(body)));
        }
        return this;
    }

    private FakeWeb Set(string path, HttpStatusCode status, byte[] body, string? contentType = null)
    {
        lock (_routes)
            _routes[path] = (status, body, contentType);
        return this;
    }

    /// <summary>Läuft vor jeder Antwort, z. B. um zu prüfen, ob während des Abrufs eine Schreibsperre gehalten wird.</summary>
    public Func<HttpRequestMessage, Task>? OnRequest { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (OnRequest is { } hook)
            await hook(request).ConfigureAwait(false);
        (HttpStatusCode Status, byte[] Body, string? ContentType) route;
        lock (_routes)
        {
            Calls++;
            _requests.Add(request.RequestUri!.PathAndQuery);
            if (Down)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var uri = request.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);
            foreach (var r in _queryRoutes)
            {
                if (r.Path == uri.AbsolutePath && query.Contains(r.Query, StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(r.Body) };
            }
            if (!_routes.TryGetValue(request.RequestUri!.AbsolutePath, out route))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        var content = new ByteArrayContent(route.Body);
        if (route.ContentType is { } type)
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
        return new HttpResponseMessage(route.Status) { Content = content };
    }

    public static byte[] Png(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

/// <summary>
/// The only place that knows how TMDB, AniList and the anime mapping reach the network: through the named HTTP clients and
/// the settings of the bundled addon <c>snugshelf.tmdb</c>. Everything else checks behaviour through HTTP and stored data.
/// </summary>
internal static class FakeProviders
{
    public const string TmdbKey = "test-key";

    public const string KeySetting = "Addons:" + AddonFixtures.TmdbId + ":api-key";
    public const string RetryDelaySetting = "Addons:" + AddonFixtures.TmdbId + ":retry-delay";

    /// <summary>The job of the addon that loads the anime mapping.</summary>
    public const string AnimeMappingJobKind = AddonFixtures.TmdbId + ":anime-mapping";

    /// <summary>
    /// TMDB and every image download go to <paramref name="web"/>, without a network and without waits between two tries.
    /// TMDB has a key only with <paramref name="withTmdb"/>, its images reach <paramref name="web"/> either way.
    /// <paramref name="aniList"/> and <paramref name="animeMapping"/> answer the season list and the mapping download.
    /// </summary>
    public static void Use(IServiceCollection services, HttpMessageHandler web, bool withTmdb = true,
        HttpMessageHandler? aniList = null, HttpMessageHandler? animeMapping = null)
    {
        services.AddSingleton(new TestHostSetting(KeySetting, withTmdb ? TmdbKey : null));
        services.AddSingleton(new TestHostSetting(RetryDelaySetting, "00:00:00"));
        services.AddSingleton(new SafeDownloader(web, DownloadLimits.Default));
        Answer(services, "tmdb", web);
        Answer(services, "images", web);
        if (aniList is not null)
            Answer(services, "anilist", aniList);
        if (animeMapping is not null)
            Answer(services, "anime-mapping", animeMapping);
    }

    private static void Answer(IServiceCollection services, string client, HttpMessageHandler handler) =>
        services.AddHttpClient(TestFirstPartyClients.NameOf(client)).ConfigurePrimaryHttpMessageHandler(() => handler);

    /// <summary>Runs the anime mapping job once and waits until it ends in <paramref name="expected"/>.</summary>
    public static async Task<Job> RunAnimeMappingAsync(ItemHost host, JobState expected = JobState.Succeeded)
    {
        var job = await host.Host.Services.GetRequiredService<IJobScheduler>()
            .EnqueueAsync(new JobRequest(AnimeMappingJobKind), TestContext.Current.CancellationToken);
        return await host.WaitForJobAsync(job.JobId, expected);
    }
}
