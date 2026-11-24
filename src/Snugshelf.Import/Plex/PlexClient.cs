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
internal sealed class PlexClient(IHttpClientFactory clients)
{
    /// <summary>plex.tv für die Server-Tokens der Home-User und Freunde (<c>shared_servers</c>).</summary>
    public static readonly Uri PlexTv = new("https://plex.tv/");

    private const string ClientIdentifier = "snugshelf-import";

    public async Task<JsonElement> GetJsonAsync(Uri server, string? token, string relative, CancellationToken cancellationToken, int? start = null, int? size = null)
    {
        var text = await GetTextAsync(server, token, relative, "application/json", cancellationToken, start, size).ConfigureAwait(false);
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

    private async Task<string> GetTextAsync(Uri server, string? token, string relative, string accept, CancellationToken cancellationToken, int? start = null, int? size = null)
    {
        using var client = clients.CreateClient(PlexSource.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(WithSlash(server), relative));
        if (!string.IsNullOrEmpty(token))
            request.Headers.TryAddWithoutValidation("X-Plex-Token", token);
        request.Headers.TryAddWithoutValidation("X-Plex-Product", "Snugshelf");
        request.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", ClientIdentifier);
        request.Headers.Accept.ParseAdd(accept);
        if (start is { } s && size is { } n)
        {
            request.Headers.TryAddWithoutValidation("X-Plex-Container-Start", s.ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("X-Plex-Container-Size", n.ToString(CultureInfo.InvariantCulture));
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new SourceUnavailableException(ImportErrors.SourceUnreachable, $"{server.Host} is not reachable.", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SourceUnavailableException(ImportErrors.SourceUnreachable, $"{server.Host} did not answer in time.", e);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new SourceUnavailableException(ImportErrors.SourceUnauthorized, $"{server.Host} rejected the token for {PathOf(relative)}.");
            if (!response.IsSuccessStatusCode)
                throw new SourceUnavailableException(ImportErrors.SourceBadResponse, $"{server.Host} answered {(int)response.StatusCode} for {PathOf(relative)}.");
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static Uri WithSlash(Uri server) =>
        server.AbsoluteUri.EndsWith('/') ? server : new Uri(server.AbsoluteUri + "/");

    private static string PathOf(string relative) => "/" + relative.Split('?')[0];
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
