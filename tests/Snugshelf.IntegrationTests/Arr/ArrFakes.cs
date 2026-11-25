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

    /// <summary>Jede Anfrage mit Methode, Pfad (ohne <c>/base</c>), Query und Body (<c>m4-arr-delete</c>: Prüfung auf D20).</summary>
    public ConcurrentQueue<ArrRequest> Log { get; } = new();

    /// <summary>
    /// Zustandsbehaftete Instanz aus <c>tests/fixtures/arr/cleanup</c> (schreibende Aufrufe ändern sie). Gesetzt beantwortet sie
    /// alle <c>/api/v3</c>-Pfade außer <c>system/status</c> und <c>rootfolder</c>.
    /// </summary>
    public FakeArrScenario? Scenario { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri!;
        Requests.Enqueue(uri.Host + uri.PathAndQuery);
        Methods.Enqueue(request.Method);
        var app = uri.Host.StartsWith("radarr", StringComparison.Ordinal) ? "radarr" : "sonarr";
        // Sonarr läuft im Test unter dem URL-Präfix /base: Der Client muss ihn behalten.
        var path = uri.AbsolutePath.StartsWith("/base/", StringComparison.Ordinal) ? uri.AbsolutePath["/base".Length..] : uri.AbsolutePath;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var logged = new ArrRequest(app, request.Method, path, uri.Query, body);
        Log.Enqueue(logged);
        if (Down)
            throw new HttpRequestException("Connection refused");
        if (!request.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != ApiKey)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (Scenario is { } scenario && path is not ("/api/v3/system/status" or "/api/v3/rootfolder"))
            return scenario.Intercept?.Invoke(logged) ?? scenario.Handle(logged);
        if (Derived(app, path, uri.Query) is { } derived)
            return derived;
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
            return new HttpResponseMessage(status);
        }
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(ArrFixtures.Read(fixture), Encoding.UTF8, "application/json"),
        };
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

/// <summary>Eine protokollierte Anfrage an den Fake (Pfad ohne URL-Präfix, Query mit <c>?</c>).</summary>
internal sealed record ArrRequest(string App, HttpMethod Method, string Path, string Query, string? Body)
{
    public override string ToString() => $"{App} {Method} {Path}{Query}";
}

/// <summary>
/// Radarr und Sonarr als zustandsbehaftete Instanz aus <c>tests/fixtures/arr/cleanup</c> (Form nach <c>openapi.json</c>, API v3,
/// Branch <c>develop</c>, geprüft 2026-11-25; Werte erfunden): Radarr Film 31 mit zwei Dateien (311, 312) und Film 32 (321), Sonarr
/// Serie 41 mit zwei Staffeln samt <c>seasons</c>-Array, Episoden 4101/4102/4201/4202 (ohne Datei) und Dateien 411/412/421.
/// <c>DELETE …file/{id}</c> entfernt die Datei aus dem Zustand und, über <see cref="Mappings"/>, von der Platte; unbekannte IDs → 404.
/// <c>PUT</c> übernimmt den Body unverändert. <see cref="Intercept"/> ersetzt einzelne Antworten (Fehler, Upgrade dazwischen).
/// </summary>
internal sealed class FakeArrScenario
{
    private readonly Lock _gate = new();

    public JsonArray Movies { get; } = Load("radarr-movie.json");

    public JsonArray MovieFiles { get; } = Load("radarr-moviefile.json");

    public JsonArray Series { get; } = Load("sonarr-series.json");

    public JsonArray Episodes { get; } = Load("sonarr-episode.json");

    public JsonArray EpisodeFiles { get; } = Load("sonarr-episodefile.json");

    /// <summary>*arr-Präfix → lokaler Ordner (wie die Pfad-Mappings der Instanz), damit ein <c>DELETE</c> die Datei wirklich löscht.</summary>
    public Dictionary<string, string> Mappings { get; } = new(StringComparer.Ordinal);

    /// <summary>Antwort vor dem Zustand; <c>null</c> = normal weiter.</summary>
    public Func<ArrRequest, HttpResponseMessage?>? Intercept { get; set; }

    public static JsonNode Fixture(string name) => JsonNode.Parse(ArrFixtures.Read(Path.Combine("cleanup", name)))!;

    private static JsonArray Load(string name) => Fixture(name).AsArray();

    /// <summary>Lokaler Pfad einer *arr-Datei über <see cref="Mappings"/>.</summary>
    public string? Local(string? arrPath)
    {
        if (arrPath is null)
            return null;
        foreach (var (from, to) in Mappings)
        {
            if (arrPath.StartsWith(from + "/", StringComparison.Ordinal))
                return to + arrPath[from.Length..];
        }
        return null;
    }

    public HttpResponseMessage Handle(ArrRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            var segments = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries); // api, v3, resource, id?
            if (segments.Length < 3)
                return Status(HttpStatusCode.NotFound);
            var resource = segments[2];
            int? id = segments.Length > 3 && int.TryParse(segments[3], out var n) ? n : null;
            var query = System.Web.HttpUtility.ParseQueryString(request.Query);
            return (request.App, resource, request.Method.Method, id) switch
            {
                ("radarr", "movie", "GET", null) => Ok(Filter(Movies, "tmdbId", query["tmdbId"])),
                ("radarr", "movie", "GET", { } m) => Single(Movies, m),
                ("radarr", "movie", "PUT", { } m) => Replace(Movies, m, request.Body, HttpStatusCode.Accepted),
                ("radarr", "movie", "DELETE", { } m) => Remove(Movies, m, deleteFile: false),
                ("radarr", "moviefile", "GET", null) when query["movieId"] is { } movie => Ok(Filter(MovieFiles, "movieId", movie)),
                ("radarr", "moviefile", "DELETE", { } f) => Remove(MovieFiles, f, deleteFile: true),
                ("sonarr", "series", "GET", null) => Ok(Filter(Series, "tvdbId", query["tvdbId"])),
                ("sonarr", "series", "GET", { } s) => Single(Series, s),
                ("sonarr", "series", "PUT", { } s) => Replace(Series, s, request.Body, HttpStatusCode.OK),
                ("sonarr", "series", "DELETE", { } s) => Remove(Series, s, deleteFile: false),
                ("sonarr", "episode", "GET", null) when query["seriesId"] is { } series => Ok(Filter(Episodes, "seriesId", series)),
                ("sonarr", "episode", "PUT", null) when segments is [_, _, _, "monitor"] => MonitorEpisodes(request.Body),
                ("sonarr", "episodefile", "GET", null) when query["seriesId"] is { } series => Ok(Filter(EpisodeFiles, "seriesId", series)),
                ("sonarr", "episodefile", "GET", null) => Status(HttpStatusCode.BadRequest),
                ("sonarr", "episodefile", "DELETE", { } f) => RemoveEpisodeFile(f),
                _ => Status(HttpStatusCode.NotFound),
            };
        }
    }

    /// <summary>Ersetzt die Sonarr-Datei <paramref name="oldId"/> durch <paramref name="replacement"/> (Upgrade): Zustand, Episoden und Platte.</summary>
    public void Upgrade(int oldId, JsonObject replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        lock (_gate)
        {
            var old = EpisodeFiles.Single(f => (int)f!["id"]! == oldId)!;
            var oldPath = Local((string?)old["path"]);
            var newPath = Local((string?)replacement["path"]);
            EpisodeFiles.Remove(old);
            EpisodeFiles.Add(replacement);
            if (oldPath is not null && oldPath != newPath)
                File.Delete(oldPath);
            if (newPath is not null)
                File.WriteAllText(newPath, "upgrade");
            foreach (var episode in Episodes.Where(e => (int)e!["episodeFileId"]! == oldId))
                episode!["episodeFileId"] = (int)replacement["id"]!;
        }
    }

    private static JsonArray Filter(JsonArray list, string field, string? value) =>
        new([.. list.Where(e => value is null || e![field]?.ToString() == value).Select(e => e!.DeepClone())]);

    private static HttpResponseMessage Single(JsonArray list, int id) =>
        list.FirstOrDefault(e => (int)e!["id"]! == id) is { } found ? Ok(found.DeepClone()) : Status(HttpStatusCode.NotFound);

    private static HttpResponseMessage Replace(JsonArray list, int id, string? body, HttpStatusCode status)
    {
        var found = list.FirstOrDefault(e => (int)e!["id"]! == id);
        if (found is null || body is null)
            return Status(HttpStatusCode.NotFound);
        var index = list.IndexOf(found);
        list[index] = JsonNode.Parse(body);
        return Ok(list[index]!.DeepClone(), status);
    }

    private HttpResponseMessage Remove(JsonArray list, int id, bool deleteFile)
    {
        var found = list.FirstOrDefault(e => (int)e!["id"]! == id);
        if (found is null)
            return Status(HttpStatusCode.NotFound);
        list.Remove(found);
        if (deleteFile && Local((string?)found["path"]) is { } path)
            File.Delete(path);
        return Status(HttpStatusCode.OK);
    }

    private HttpResponseMessage RemoveEpisodeFile(int id)
    {
        var response = Remove(EpisodeFiles, id, deleteFile: true);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            foreach (var episode in Episodes.Where(e => (int)e!["episodeFileId"]! == id))
            {
                episode!["episodeFileId"] = 0;
                episode["hasFile"] = false;
            }
        }
        return response;
    }

    /// <summary><c>PUT /api/v3/episode/monitor</c>: 200 ohne Inhalt (die Spec nennt keinen Body).</summary>
    private HttpResponseMessage MonitorEpisodes(string? body)
    {
        var request = JsonNode.Parse(body ?? "{}")!;
        var ids = request["episodeIds"]!.AsArray().Select(i => (int)i!).ToHashSet();
        foreach (var episode in Episodes.Where(e => ids.Contains((int)e!["id"]!)))
            episode!["monitored"] = (bool)request["monitored"]!;
        return Status(HttpStatusCode.OK);
    }

    private static HttpResponseMessage Ok(JsonNode node, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Status(HttpStatusCode status) => new(status);
}
