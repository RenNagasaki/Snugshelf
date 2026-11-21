using System.Collections.Concurrent;
using System.Net;
using System.Text;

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

    public bool Down { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var uri = request.RequestUri!;
        Requests.Enqueue(uri.Host + uri.PathAndQuery);
        if (Down)
            throw new HttpRequestException("Connection refused");
        if (!request.Headers.TryGetValues("X-Api-Key", out var keys) || keys.Single() != ApiKey)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var app = uri.Host.StartsWith("radarr", StringComparison.Ordinal) ? "radarr" : "sonarr";
        // Sonarr läuft im Test unter dem URL-Präfix /base: Der Client muss ihn behalten.
        var path = uri.AbsolutePath.StartsWith("/base/", StringComparison.Ordinal) ? uri.AbsolutePath["/base".Length..] : uri.AbsolutePath;
        var fixture = (app, path, uri.Query) switch
        {
            (_, "/api/v3/system/status", _) => $"{app}-system-status.json",
            ("sonarr", "/api/v3/rootfolder", _) => "sonarr-rootfolder.json",
            ("sonarr", "/api/v3/series", _) => "sonarr-series.json",
            ("sonarr", "/api/v3/episodefile", "?seriesId=11") => "sonarr-episodefile-11.json",
            ("sonarr", "/api/v3/episodefile", _) => null,
            ("radarr", "/api/v3/movie", _) => "radarr-movie.json",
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
}
