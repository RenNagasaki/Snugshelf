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

    public static bool Exists(string name) => File.Exists(Path.Combine(Folder.Value, name));
}

/// <summary>
/// Spielt eine Sonarr- bzw. Radarr-Instanz unter <c>http://sonarr.test</c>/<c>http://radarr.test</c> aus den Fixtures nach.
/// Prüft den Header <c>X-Api-Key</c> und zählt die Anfragen je Pfad (Massenabruf, Review GAP-7).
/// Several instances (D145): every host starting with <c>radarr</c> or <c>sonarr</c> is served, e.g. <c>radarr4k.test</c>;
/// <see cref="Scenarios"/> gives a host its own state and <see cref="DownHosts"/> takes a single host offline.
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

    /// <summary>Per host (<c>radarr4k.test</c>): its own state, before <see cref="Scenario"/>.</summary>
    public ConcurrentDictionary<string, FakeArrScenario> Scenarios { get; } = new(StringComparer.Ordinal);

    /// <summary>Hosts that refuse connections while the others answer.</summary>
    public ConcurrentDictionary<string, bool> DownHosts { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The four instances of the shared-folder fixtures (<c>tests/fixtures/arr/shared</c>): Radarr and Radarr 4K share
    /// <c>/movies/Dune (2021)</c> (1080p file 511, 2160p file 611), Sonarr and Sonarr 4K share <c>/tv/One Piece</c>
    /// (season 1 in Sonarr, season 2 in Sonarr 4K).
    /// </summary>
    public void UseSharedFolderFixtures()
    {
        foreach (var host in SharedHosts)
            Scenarios[host + ".test"] = new FakeArrScenario(Path.Combine("shared", host));
    }

    public static readonly IReadOnlyList<string> SharedHosts = ["radarr", "radarr4k", "sonarr", "sonarr4k"];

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
        var logged = new ArrRequest(app, request.Method, path, uri.Query, body, uri.Host);
        Log.Enqueue(logged);
        if (Down || DownHosts.ContainsKey(uri.Host))
            throw new HttpRequestException("Connection refused");
        if (!request.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != ApiKey)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var hostScenario = Scenarios.TryGetValue(uri.Host, out var own) ? own : Scenario;
        if (hostScenario is { } scenario && !SharedResources.Contains(path))
            return scenario.Intercept?.Invoke(logged) ?? scenario.Handle(logged);
        if (Derived(app, path, uri.Query) is { } derived)
            return derived;
        var fixture = (app, path, uri.Query) switch
        {
            (_, "/api/v3/system/status", _) => $"{app}-system-status.json",
            (_, "/api/v3/rootfolder", _) => $"{app}-rootfolder.json",
            (_, "/api/v3/qualityprofile", "") => $"{app}-qualityprofile.json",
            (_, "/api/v3/tag", "") => $"{app}-tag.json",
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

    /// <summary>Answered from the top-level fixtures even when a scenario serves the host.</summary>
    private static readonly HashSet<string> SharedResources =
        ["/api/v3/system/status", "/api/v3/rootfolder", "/api/v3/qualityprofile", "/api/v3/tag"];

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
internal sealed record ArrRequest(string App, HttpMethod Method, string Path, string Query, string? Body, string Host = "")
{
    public override string ToString() => $"{App} {Method} {Path}{Query}";

    /// <summary>With the host, for tests with several instances of one kind.</summary>
    public string WithHost => $"{Method} {Host}{Path}{Query}";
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

    /// <summary>State from <c>tests/fixtures/arr/{folder}</c>; a missing list file is an empty list.</summary>
    public FakeArrScenario(string folder = "cleanup")
    {
        Movies = Load(folder, "radarr-movie.json");
        MovieFiles = Load(folder, "radarr-moviefile.json");
        Series = Load(folder, "sonarr-series.json");
        Episodes = Load(folder, "sonarr-episode.json");
        EpisodeFiles = Load(folder, "sonarr-episodefile.json");
    }

    public JsonArray Movies { get; }

    public JsonArray MovieFiles { get; }

    public JsonArray Series { get; }

    public JsonArray Episodes { get; }

    public JsonArray EpisodeFiles { get; }

    /// <summary>*arr-Präfix → lokaler Ordner (wie die Pfad-Mappings der Instanz), damit ein <c>DELETE</c> die Datei wirklich löscht.</summary>
    public Dictionary<string, string> Mappings { get; } = new(StringComparer.Ordinal);

    /// <summary>Antwort vor dem Zustand; <c>null</c> = normal weiter.</summary>
    public Func<ArrRequest, HttpResponseMessage?>? Intercept { get; set; }

    public static JsonNode Fixture(string name) => JsonNode.Parse(ArrFixtures.Read(Path.Combine("cleanup", name)))!;

    private static JsonArray Load(string folder, string name) =>
        ArrFixtures.Exists(Path.Combine(folder, name)) ? JsonNode.Parse(ArrFixtures.Read(Path.Combine(folder, name)))!.AsArray() : [];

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
                ("radarr", "movie", "GET", null) => Ok(WithMovieFile(Filter(Movies, "tmdbId", query["tmdbId"]))),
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

    /// <summary>Radarr <c>MovieResource.movieFile</c>: the file <c>movieFileId</c> names, from the current state.</summary>
    private JsonArray WithMovieFile(JsonArray movies)
    {
        foreach (var movie in movies)
        {
            var fileId = (int?)movie!["movieFileId"] ?? 0;
            var file = MovieFiles.FirstOrDefault(f => (int)f!["id"]! == fileId);
            if (file is not null)
                movie["movieFile"] = file.DeepClone();
            else
                movie.AsObject().Remove("movieFile");
        }
        return movies;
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
