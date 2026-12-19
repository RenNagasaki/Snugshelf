using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Plex;

/// <summary>
/// Einziger HTTP-Zugriff auf einen Plex Media Server und plex.tv (IMPORT „Endpunkte gegen die Specs“, D34). Token nur
/// als Header <c>X-Plex-Token</c>, nie in einer URL (Review M-8). Paginierung über <c>X-Plex-Container-Start</c>/<c>-Size</c>.
/// Fehler → <see cref="SourceUnavailableException"/>: nicht erreichbar oder Zeitüberschreitung →
/// <see cref="ImportErrors.SourceUnreachable"/>, 401/403 → <see cref="ImportErrors.SourceUnauthorized"/>, anderer HTTP-Fehler
/// oder keine Plex-Antwort → <see cref="ImportErrors.SourceBadResponse"/> (D99). Nur lesend.
/// </summary>
internal sealed class PlexClient(IHttpClientFactory clients, PlexRetryPolicy? retry = null)
{
    /// <summary>plex.tv für die Server-Tokens der Home-User und Freunde (<c>shared_servers</c>).</summary>
    public static readonly Uri PlexTv = new("https://plex.tv/");

    /// <summary>Watchlists (unofficial, IMPORT "Watchlists").</summary>
    public static readonly Uri Discover = new("https://discover.provider.plex.tv/");

    /// <summary>Plex metadata agent: GUIDs of a watchlist entry.</summary>
    public static readonly Uri MetadataProvider = new("https://metadata.provider.plex.tv/");

    /// <summary>Community GraphQL (friends' watchlists).</summary>
    public static readonly Uri Community = new("https://community.plex.tv/");

    private const string DefaultClientIdentifier = "snugshelf-import";

    private readonly PlexRetryPolicy _retry = retry ?? PlexRetryPolicy.Default;

    public async Task<JsonElement> GetJsonAsync(Uri server, string? token, string relative, CancellationToken cancellationToken, int? start = null, int? size = null)
    {
        var text = await GetTextAsync(server, token, relative, "application/json", cancellationToken, start, size).ConfigureAwait(false);
        return Container(text, relative);
    }

    /// <summary>
    /// Alle <c>Metadata</c>-Einträge einer Liste, seitenweise. Endet, wenn eine Seite weniger als <paramref name="pageSize"/>
    /// Einträge liefert oder <c>totalSize</c> erreicht ist.
    /// </summary>
    public async IAsyncEnumerable<JsonElement> GetPagedAsync(
        Uri server, string? token, string relative, int pageSize, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var start = 0;
        while (true)
        {
            var container = await GetJsonAsync(server, token, relative, cancellationToken, start, pageSize).ConfigureAwait(false);
            var count = 0;
            foreach (var entry in PlexJson.Array(container, "Metadata"))
            {
                count++;
                yield return entry;
            }
            start += count;
            var total = PlexJson.Long(container, "totalSize");
            if (count < pageSize || (total is { } t && start >= t))
                yield break;
        }
    }

    /// <summary>
    /// <c>GET /api/servers/{machineIdentifier}/shared_servers</c> auf plex.tv: <c>userID</c> → (<c>accessToken</c>, <c>email</c>).
    /// plex.tv antwortet mit XML (python-plexapi), JSON wird ebenso gelesen.
    /// </summary>
    public async Task<Dictionary<string, (string Token, string? Email)>> GetSharedServersAsync(string ownerToken, string machineIdentifier, CancellationToken cancellationToken)
    {
        var relative = "api/servers/" + Uri.EscapeDataString(machineIdentifier) + "/shared_servers";
        var text = await GetTextAsync(PlexTv, ownerToken, relative, "application/xml", cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        try
        {
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(trimmed);
                var container = doc.RootElement.GetProperty("MediaContainer");
                foreach (var shared in PlexJson.Array(container, "SharedServer"))
                    Add(PlexJson.Str(shared, "userID"), PlexJson.Str(shared, "accessToken"), PlexJson.Str(shared, "email"));
            }
            else
            {
                foreach (var shared in XDocument.Parse(trimmed).Descendants("SharedServer"))
                    Add((string?)shared.Attribute("userID"), (string?)shared.Attribute("accessToken"), (string?)shared.Attribute("email"));
            }
        }
        catch (Exception e) when (e is JsonException or System.Xml.XmlException or KeyNotFoundException or InvalidOperationException)
        {
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "plex.tv sent no readable list of shared servers.", e);
        }
        return result;

        void Add(string? userId, string? accessToken, string? email)
        {
            if (!string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(accessToken))
                result[userId] = (accessToken, string.IsNullOrEmpty(email) ? null : email);
        }
    }

    /// <summary>
    /// One request whose status the caller judges (plex.tv answers 404 for an expired PIN or a private watchlist). A
    /// connection error still throws; 429 backs off per <see cref="PlexRetryPolicy"/>, then <see cref="PlexErrors.RateLimited"/>.
    /// </summary>
    public async Task<PlexAnswer> SendAsync(PlexCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        for (var attempt = 1; ; attempt++)
        {
            using var client = clients.CreateClient(PlexSource.HttpClientName);
            using var request = new HttpRequestMessage(call.Method, new Uri(WithSlash(call.Server), call.Relative));
            if (!string.IsNullOrEmpty(call.Token))
                request.Headers.TryAddWithoutValidation("X-Plex-Token", call.Token);
            request.Headers.TryAddWithoutValidation("X-Plex-Product", "Snugshelf");
            request.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", call.ClientIdentifier ?? DefaultClientIdentifier);
            request.Headers.Accept.ParseAdd(call.Accept);
            if (call.Start is { } s && call.Size is { } n)
            {
                request.Headers.TryAddWithoutValidation("X-Plex-Container-Start", s.ToString(CultureInfo.InvariantCulture));
                request.Headers.TryAddWithoutValidation("X-Plex-Container-Size", n.ToString(CultureInfo.InvariantCulture));
            }
            if (call.JsonBody is { } body)
                request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new SourceUnavailableException(ImportErrors.SourceUnreachable, $"{call.Server.Host} is not reachable.", e);
            }
            catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                throw new SourceUnavailableException(ImportErrors.SourceUnreachable, $"{call.Server.Host} did not answer in time.", e);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    if (attempt >= _retry.Attempts)
                        throw new SourceUnavailableException(PlexErrors.RateLimited, $"{call.Server.Host} kept answering 429 for {PathOf(call.Relative)}.");
                    await _retry.Delay(_retry.Wait(attempt, response.Headers.RetryAfter?.Delta), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return new PlexAnswer(response.StatusCode, text);
            }
        }
    }

    /// <summary>A file such as an account picture, at most <paramref name="maxBytes"/>; <c>null</c> on any failure.</summary>
    public async Task<byte[]?> TryGetBytesAsync(Uri url, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme != Uri.UriSchemeHttps)
            return null;
        using var client = clients.CreateClient(PlexSource.HttpClientName);
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary><c>MediaContainer</c> of a Plex JSON answer, else <see cref="ImportErrors.SourceBadResponse"/>.</summary>
    public static JsonElement Container(string text, string relative)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("MediaContainer", out var container))
                throw new SourceUnavailableException(ImportErrors.SourceBadResponse, $"The server sent no Plex answer for {PathOf(relative)}.");
            return container.Clone();
        }
        catch (JsonException e)
        {
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, $"The server sent no Plex JSON for {PathOf(relative)}.", e);
        }
    }

    /// <summary>Root of a plain JSON answer (plex.tv v2), else <see cref="ImportErrors.SourceBadResponse"/>.</summary>
    public static JsonElement Root(string text, string relative)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, $"plex.tv sent no JSON for {PathOf(relative)}.", e);
        }
    }

    /// <summary>Error of a non-success answer: 401/403 → unauthorized, else bad response.</summary>
    public static SourceUnavailableException Failure(PlexCall call, HttpStatusCode status)
    {
        ArgumentNullException.ThrowIfNull(call);
        return status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? new SourceUnavailableException(ImportErrors.SourceUnauthorized, $"{call.Server.Host} rejected the token for {PathOf(call.Relative)}.")
            : new SourceUnavailableException(ImportErrors.SourceBadResponse, $"{call.Server.Host} answered {(int)status} for {PathOf(call.Relative)}.");
    }

    private async Task<string> GetTextAsync(Uri server, string? token, string relative, string accept, CancellationToken cancellationToken, int? start = null, int? size = null)
    {
        var call = new PlexCall(HttpMethod.Get, server, relative, token, accept, Start: start, Size: size);
        var answer = await SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (!answer.IsSuccess)
            throw Failure(call, answer.Status);
        return answer.Body;
    }

    private static Uri WithSlash(Uri server) =>
        server.AbsoluteUri.EndsWith('/') ? server : new Uri(server.AbsoluteUri + "/");

    internal static string PathOf(string relative) => "/" + relative.Split('?')[0];
}

/// <summary>One request to Plex or plex.tv. Tokens only as header, never in the URL (review M-8).</summary>
internal sealed record PlexCall(
    HttpMethod Method,
    Uri Server,
    string Relative,
    string? Token,
    string Accept = "application/json",
    string? ClientIdentifier = null,
    string? JsonBody = null,
    int? Start = null,
    int? Size = null);

internal sealed record PlexAnswer(HttpStatusCode Status, string Body)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;
}

/// <summary>
/// Backoff on 429 (plex.tv may lock out for long periods, IMPORT "Unofficial Plex endpoints"): <see cref="Attempts"/> tries
/// in all, waits 2, 4, ... seconds or the shorter <c>Retry-After</c>. Tests replace <see cref="Delay"/>.
/// </summary>
public sealed class PlexRetryPolicy
{
    public static PlexRetryPolicy Default { get; } = new();

    public int Attempts { get; init; } = 3;

    public TimeSpan MaxWait { get; init; } = TimeSpan.FromSeconds(60);

    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public TimeSpan Wait(int attempt, TimeSpan? retryAfter)
    {
        var backoff = TimeSpan.FromSeconds(Math.Pow(2, attempt));
        var wait = retryAfter is { } after && after > TimeSpan.Zero && after < backoff ? after : backoff;
        return wait > MaxWait ? MaxWait : wait;
    }
}

/// <summary>Lesen der locker typisierten Plex-Antworten (Zahlen mal als Text, mal als Zahl).</summary>
internal static class PlexJson
{
    public static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            }
            : null;

    public static long? Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetInt64(out var l) ? l : (long)Math.Floor(v.GetDouble());
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    public static double? Double(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    public static DateTimeOffset? Time(JsonElement e, string name) =>
        Long(e, name) is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    public static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray()
            : [];

    public static JsonElement? Object(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    /// <summary>Wert einer Einstellung aus <c>Setting[]</c> (Bibliothek) bzw. <c>Preferences.Setting[]</c> (Serie).</summary>
    public static string? Setting(IEnumerable<JsonElement> settings, string id, bool fallbackToDefault)
    {
        foreach (var setting in settings)
        {
            if (Str(setting, "id") != id)
                continue;
            var value = Str(setting, "value");
            return string.IsNullOrEmpty(value) && fallbackToDefault ? Str(setting, "default") : value;
        }
        return null;
    }
}
