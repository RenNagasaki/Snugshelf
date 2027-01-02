using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Snugshelf.Tests.Shared.Plex;

/// <summary>
/// Plex-Server und plex.tv im Speicher hinter einem <see cref="HttpMessageHandler"/> (keine echte Plex-Instanz, nur
/// Fixtures aus <c>tests/fixtures/plex/</c>). In jedes Testprojekt eingebunden, das ihn braucht (verlinkte Datei), ohne Typen des Plex-Codes.
/// Antworten liefern registrierte Handler (der zuletzt registrierte gewinnt), Paginierung über
/// <c>X-Plex-Container-Start</c>/<c>-Size</c> schneidet <c>MediaContainer.Metadata</c> zu. Jede Anfrage steht in <see cref="Requests"/>.
/// </summary>
public sealed class PlexFakeServer
{
    public static readonly Uri Url = new("http://plex.test:32400/");
    public const string PlexTvHost = "plex.tv";

    private readonly List<Func<PlexRequest, PlexResponse?>> _handlers = [];

    public ConcurrentQueue<PlexRequest> Requests { get; } = new();

    /// <summary>plex.tv nicht erreichbar (Verbindungsfehler).</summary>
    public bool PlexTvDown { get; set; }

    /// <summary>Plex-Server nicht erreichbar (Verbindungsfehler).</summary>
    public bool ServerDown { get; set; }

    public static string FixturePath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "fixtures", "plex", .. parts]);

    public static string Fixture(params string[] parts) => File.ReadAllText(FixturePath(parts));

    public void On(Func<PlexRequest, PlexResponse?> handler)
    {
        lock (_handlers)
            _handlers.Add(handler);
    }

    /// <summary>Feste Antwort für einen Pfad (ohne führenden <c>/</c>, ohne Query) auf dem Plex-Server.</summary>
    public void On(string path, string body, HttpStatusCode status = HttpStatusCode.OK) =>
        On(r => r.Host == Url.Host && r.Path == path ? new PlexResponse(status, body) : null);

    public HttpMessageHandler CreateHandler() => new Handler(this);

    private PlexResponse Answer(PlexRequest request)
    {
        List<Func<PlexRequest, PlexResponse?>> handlers;
        lock (_handlers)
            handlers = [.. _handlers];
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            if (handlers[i](request) is { } response)
                return response;
        }
        return new PlexResponse(HttpStatusCode.NotFound, "");
    }

    private static string Page(string body, int start, int size)
    {
        if (!body.TrimStart().StartsWith('{') || JsonNode.Parse(body) is not JsonObject root
            || root["MediaContainer"] is not JsonObject container || container["Metadata"] is not JsonArray metadata)
            return body;
        var all = metadata.Select(m => m?.DeepClone()).ToList();
        var page = new JsonArray([.. all.Skip(start).Take(size)]);
        container["Metadata"] = page;
        container["size"] = page.Count;
        container["totalSize"] = all.Count;
        container["offset"] = start;
        return root.ToJsonString();
    }

    private sealed class Handler(PlexFakeServer server) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Yield();
            var uri = request.RequestUri!;
            var info = new PlexRequest(
                uri,
                uri.Host,
                uri.AbsolutePath.TrimStart('/'),
                Header(request, "X-Plex-Token"),
                ParseQuery(uri.Query),
                int.TryParse(Header(request, "X-Plex-Container-Start"), out var start) ? start : null,
                int.TryParse(Header(request, "X-Plex-Container-Size"), out var size) ? size : null,
                request.Headers.Accept.ToString(),
                request.Method.Method,
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false),
                Header(request, "X-Plex-Client-Identifier"));
            server.Requests.Enqueue(info);
            if ((info.Host == PlexTvHost && server.PlexTvDown) || (info.Host == Url.Host && server.ServerDown))
                throw new HttpRequestException("Connection refused (fake)");

            var answer = server.Answer(info);
            var body = !answer.Paged && answer.Status == HttpStatusCode.OK && info.Start is { } s && info.Size is { } n ? Page(answer.Body, s, n) : answer.Body;
            var response = new HttpResponseMessage(answer.Status) { Content = new StringContent(body, Encoding.UTF8, answer.ContentType) };
            if (answer.RetryAfter is { } retryAfter)
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(retryAfter);
            return response;
        }

        private static string? Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=', StringComparison.Ordinal);
                var key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
                result[key] = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..]);
            }
            return result;
        }
    }
}

/// <summary>Eine Anfrage an den Fake (Pfad ohne führenden <c>/</c>, Query entschlüsselt, z. B. <c>viewedAt&gt;</c>).</summary>
public sealed record PlexRequest(
    Uri Uri, string Host, string Path, string? Token, IReadOnlyDictionary<string, string> Query, int? Start, int? Size, string Accept, string Method = "GET", string? Body = null,
    string? ClientIdentifier = null);

/// <summary>An answer of the fake; <paramref name="Paged"/>: the body already is the page the request asked for (large lists).</summary>
public sealed record PlexResponse(
    HttpStatusCode Status, string Body, string ContentType = "application/json", TimeSpan? RetryAfter = null, bool Paged = false);
