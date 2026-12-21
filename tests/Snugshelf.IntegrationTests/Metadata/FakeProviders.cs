using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Metadata.Refresh;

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

/// <summary>Backoff ohne Warten.</summary>
internal sealed class NoDelayTime : TimeProvider
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
}

internal sealed class FakeTmdbProvider(TmdbClient? client) : ITmdbClientProvider
{
    public TmdbClient? Client => client;
}

internal static class FakeProviders
{
    /// <summary>TMDB und Bild-Downloads gehen an <paramref name="web"/>, ohne Netz.</summary>
    public static void Use(IServiceCollection services, FakeWeb web, bool withTmdb = true)
    {
        services.AddSingleton<ITmdbClientProvider>(new FakeTmdbProvider(withTmdb ? new TmdbClient(new HttpClient(web), "test-key", new NoDelayTime()) : null));
        services.AddSingleton(new SafeDownloader(web, DownloadLimits.Default));
    }
}
