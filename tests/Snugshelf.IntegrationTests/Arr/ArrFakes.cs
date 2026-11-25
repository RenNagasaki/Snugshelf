using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// Antworten und Payloads aus <c>tests/fixtures/arr</c>: Form nach der <c>openapi.json</c> von Sonarr/Radarr (API v3) bzw.
/// nach <c>Webhook*Payload.cs</c> (Branch <c>develop</c>, Stand 2026-11-20), Werte erfunden, nicht gegen eine laufende Instanz aufgezeichnet.
/// </summary>
internal static class ArrFixtures
{
    private static readonly Lazy<string> Folder = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "arr");
            if (Directory.Exists(candidate))
                return candidate;
        }
        throw new DirectoryNotFoundException("tests/fixtures/arr not found above " + AppContext.BaseDirectory);
    });

    public static string Read(string name) => File.ReadAllText(Path.Combine(Folder.Value, name));
}

/// <summary>
/// Spielt eine Sonarr- bzw. Radarr-Instanz unter <c>http://sonarr.test</c>/<c>http://radarr.test</c> aus den Fixtures nach.
/// Prüft den Header <c>X-Api-Key</c> und zählt die Anfragen je Pfad (Massenabruf, Review GAP-7).
/// </summary>
internal sealed class FakeArrHandler : HttpMessageHandler
{
    public const string ApiKey = "0123456789abcdef0123456789abcdef"; // gitleaks:allow (fester Schlüssel des Fakes)

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Methoden aller Anfragen (Tests prüfen, dass nichts Schreibendes ankommt).</summary>
    public ConcurrentQueue<HttpMethod> Methods { get; } = new();

    public bool Down { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri!;
        Requests.Enqueue(uri.Host + uri.PathAndQuery);
        Methods.Enqueue(request.Method);
        if (Down)
            throw new HttpRequestException("Connection refused");
        if (!request.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != ApiKey)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var app = uri.Host.StartsWith("radarr", StringComparison.Ordinal) ? "radarr" : "sonarr";
        // Sonarr läuft im Test unter dem URL-Präfix /base: Der Client muss ihn behalten.
        var path = uri.AbsolutePath.StartsWith("/base/", StringComparison.Ordinal) ? uri.AbsolutePath["/base".Length..] : uri.AbsolutePath;
        if (Derived(app, path, uri.Query) is { } derived)
            return Task.FromResult(derived);
        var fixture = (app, path, uri.Query) switch
        {
            (_, "/api/v3/system/status", _) => $"{app}-system-status.json",
            ("sonarr", "/api/v3/rootfolder", _) => "sonarr-rootfolder.json",
            ("sonarr", "/api/v3/series", _) => "sonarr-series.json",
            ("sonarr", "/api/v3/episodefile", "?seriesId=11") => "sonarr-episodefile-11.json",
            ("sonarr", "/api/v3/episodefile", _) => null,
            ("sonarr", "/api/v3/episode", "?seriesId=11") => "sonarr-episode-11.json",
            ("radarr", "/api/v3/movie", "") => "radarr-movie.json",
            _ => null,
        };
        if (fixture is null)
        {
            // Sonarr: ohne seriesId/episodeFileIds 400 (EpisodeFileController), sonst 404.
            var status = path == "/api/v3/episodefile" && string.IsNullOrEmpty(uri.Query) ? HttpStatusCode.BadRequest : HttpStatusCode.NotFound;
            return Task.FromResult(new HttpResponseMessage(status));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ArrFixtures.Read(fixture), Encoding.UTF8, "application/json"),
        });
    }

    /// <summary>
    /// Antworten, die sich aus den Listen-Fixtures ergeben (<c>IArrClient</c>, M4): <c>movie/{id}</c>, <c>series/{id}</c>,
    /// <c>movie?tmdbId=</c>, <c>series?tvdbId=</c> und <c>moviefile?movieId=</c> (aus <c>movieFile</c> des Films).
    /// Unbekannte IDs → 404 bzw. leere Liste wie die Quelle.
    /// </summary>
    private static HttpResponseMessage? Derived(string app, string path, string query)
    {
        var list = app == "radarr" ? "radarr-movie.json" : "sonarr-series.json";
        var entries = JsonNode.Parse(ArrFixtures.Read(list))!.AsArray();
        var resource = app == "radarr" ? "/api/v3/movie/" : "/api/v3/series/";
        JsonNode? answer = null;
        if (path.StartsWith(resource, StringComparison.Ordinal) && int.TryParse(path[resource.Length..], out var id))
            answer = entries.FirstOrDefault(e => (int)e!["id"]! == id)?.DeepClone();
        else if ((app, path) is ("radarr", "/api/v3/movie") && query.StartsWith("?tmdbId=", StringComparison.Ordinal))
            answer = new JsonArray([.. entries.Where(e => e!["tmdbId"]?.ToString() == query["?tmdbId=".Length..]).Select(e => e!.DeepClone())]);
        else if ((app, path) is ("sonarr", "/api/v3/series") && query.StartsWith("?tvdbId=", StringComparison.Ordinal))
            answer = new JsonArray([.. entries.Where(e => e!["tvdbId"]?.ToString() == query["?tvdbId=".Length..]).Select(e => e!.DeepClone())]);
        else if ((app, path) is ("radarr", "/api/v3/moviefile") && query.StartsWith("?movieId=", StringComparison.Ordinal))
            answer = new JsonArray([.. entries.Where(e => e!["id"]!.ToString() == query["?movieId=".Length..] && e["movieFile"] is not null)
                .Select(e => e!["movieFile"]!.DeepClone())]);
        else
            return null;
        if (answer is null)
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
