using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Addons.Abstractions.Settings;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// The only HTTP access to a Plex Media Server and plex.tv (IMPORT "Endpoints against the specs", D34), read-only. Tokens go only
/// into the header <c>X-Plex-Token</c>, never into a URL (review M-8). Paging through <c>X-Plex-Container-Start</c>/<c>-Size</c>.
/// <para>
/// Every failure is an <see cref="ImportSourceUnavailableException"/> with a reason (D99): no connection, no answer in
/// <see cref="CallLimit"/> or a body that breaks off is <see cref="ImportFailureReason.Unreachable"/>, 401 and 403 are
/// <see cref="ImportFailureReason.Unauthorized"/>, 429 after the last try of <see cref="PlexRetry"/> is
/// <see cref="ImportFailureReason.RateLimited"/>, any other status or an answer that is not from Plex is
/// <see cref="ImportFailureReason.BadResponse"/>. A cancelled caller stays a cancellation. No exception carries a token.
/// </para>
/// </summary>
internal sealed class PlexClient
{
    /// <summary>Accounts, sign-in and the server tokens of home users and friends.</summary>
    public static readonly Uri PlexTv = new("https://plex.tv/");

    /// <summary>The own watchlist (unofficial, IMPORT "Watchlists").</summary>
    public static readonly Uri Discover = new("https://discover.provider.plex.tv/");

    /// <summary>The Plex metadata agent: GUIDs of a watchlist entry.</summary>
    public static readonly Uri MetadataProvider = new("https://metadata.provider.plex.tv/");

    /// <summary>Community GraphQL (friends' watchlists).</summary>
    public static readonly Uri Community = new("https://community.plex.tv/");

    /// <summary>One HTTP call with its body; each try after a 429 has its own.</summary>
    public static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(100);

    private const string DefaultClientIdentifier = "snugshelf-import";

    private const string PinPath = "api/v2/pins/";

    private readonly IAddonHttpClients _http;
    private readonly TimeSpan _retryDelay;
    private readonly TimeProvider _time;

    public PlexClient(IAddonHttpClients http, IAddonSettings settings, AddonContext context)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);
        _http = http;
        _retryDelay = settings.Get<TimeSpan>(PlexNames.RetryDelaySetting);
        _time = context.TimeProvider;
    }

    /// <summary>The <c>MediaContainer</c> at <paramref name="relative"/>.</summary>
    public async Task<JsonElement> GetJsonAsync(Uri server, string? token, string relative, CancellationToken cancellationToken, int? start = null, int? size = null)
    {
        var call = new PlexCall(HttpMethod.Get, server, relative, token, Start: start, Size: size);
        return Container(await GetTextAsync(call, cancellationToken).ConfigureAwait(false), relative);
    }

    /// <summary>
    /// Every <c>Metadata</c> entry of a list, page by page. Ends with a page of less than <paramref name="pageSize"/> entries or
    /// at <c>totalSize</c>.
    /// </summary>
    public async IAsyncEnumerable<JsonElement> GetPagedAsync(
        Uri server, string? token, string relative, int pageSize, [EnumeratorCancellation] CancellationToken cancellationToken)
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
    /// <c>GET /api/servers/{machineIdentifier}/shared_servers</c> on plex.tv: <c>userID</c> to (<c>accessToken</c>, <c>email</c>).
    /// plex.tv answers with XML (python-plexapi), JSON is read as well.
    /// </summary>
    public async Task<Dictionary<string, (string Token, string? Email)>> GetSharedServersAsync(string ownerToken, string machineIdentifier, CancellationToken cancellationToken)
    {
        var relative = "api/servers/" + Uri.EscapeDataString(machineIdentifier) + "/shared_servers";
        var text = await GetTextAsync(new PlexCall(HttpMethod.Get, PlexTv, relative, ownerToken, "application/xml"), cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        try
        {
            var trimmed = text.TrimStart();
            if (trimmed.StartsWith('{'))
            {
                using var doc = JsonDocument.Parse(trimmed);
                foreach (var shared in PlexJson.Array(doc.RootElement.GetProperty("MediaContainer"), "SharedServer"))
                    Add(PlexJson.Str(shared, "userID"), PlexJson.Str(shared, "accessToken"), PlexJson.Str(shared, "email"));
            }
            else
            {
                foreach (var shared in XDocument.Parse(trimmed).Descendants("SharedServer"))
                    Add((string?)shared.Attribute("userID"), (string?)shared.Attribute("accessToken"), (string?)shared.Attribute("email"));
            }
        }
        catch (Exception e) when (e is JsonException or XmlException or KeyNotFoundException or InvalidOperationException)
        {
            throw BadResponse("plex.tv sent no readable list of shared servers.");
        }
        return result;

        void Add(string? userId, string? accessToken, string? email)
        {
            if (!string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(accessToken))
                result[userId] = (accessToken, string.IsNullOrEmpty(email) ? null : email);
        }
    }

    /// <summary>
    /// One request whose status the caller judges (plex.tv answers 404 for an expired PIN or a private watchlist). No answer
    /// and a last 429 still throw; <see cref="Failure"/> turns any other status into an outage.
    /// </summary>
    public async Task<PlexAnswer> SendAsync(PlexCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.Token is { } token && token.Any(c => c is < ' ' or > '~'))
            throw new ImportSourceUnavailableException(ImportFailureReason.Unauthorized, "The token cannot be sent as a header.");
        for (var attempt = 1; ; attempt++)
        {
            var (answer, retryAfter) = await TryAsync(call, cancellationToken).ConfigureAwait(false);
            if (answer.Status != HttpStatusCode.TooManyRequests)
                return answer;
            if (attempt >= PlexRetry.Attempts)
                throw new ImportSourceUnavailableException(ImportFailureReason.RateLimited, $"{call.Server.Host} kept answering 429 for {PathOf(call.Relative)}.");
            await Task.Delay(PlexRetry.Wait(_retryDelay, attempt, retryAfter), _time, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>A file such as an account picture, at most <paramref name="maxBytes"/>; <c>null</c> on any failure.</summary>
    public async Task<byte[]?> TryGetBytesAsync(Uri url, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps)
            return null;
        using var limit = new CancellationTokenSource(CallLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var client = Create();
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
                return null;
            await using var stream = await response.Content.ReadAsStreamAsync(either.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, either.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>The <c>MediaContainer</c> of a Plex JSON answer.</summary>
    public static JsonElement Container(string text, string relative)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("MediaContainer", out var container))
                return container.Clone();
        }
        catch (JsonException)
        {
            throw BadResponse($"The server sent no Plex JSON for {PathOf(relative)}.");
        }
        throw BadResponse($"The server sent no Plex answer for {PathOf(relative)}.");
    }

    /// <summary>The root of a plain JSON answer (plex.tv v2).</summary>
    public static JsonElement Root(string text, string relative)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw BadResponse($"plex.tv sent no JSON for {PathOf(relative)}.");
        }
    }

    /// <summary>The outage behind a status outside 2xx.</summary>
    public static ImportSourceUnavailableException Failure(PlexCall call, HttpStatusCode status)
    {
        ArgumentNullException.ThrowIfNull(call);
        return status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? new ImportSourceUnavailableException(ImportFailureReason.Unauthorized, $"{call.Server.Host} rejected the token for {PathOf(call.Relative)}.")
            : BadResponse($"{call.Server.Host} answered {(int)status} for {PathOf(call.Relative)}.");
    }

    /// <summary>
    /// An answer that cannot be read. It has no inner exception, because a parser may quote the answer, which can hold tokens.
    /// </summary>
    public static ImportSourceUnavailableException BadResponse(string message) => new(ImportFailureReason.BadResponse, message);

    /// <summary>The path for messages: without the query and without the id of a PIN.</summary>
    internal static string PathOf(string relative)
    {
        var path = relative.Split('?')[0];
        return "/" + (path.StartsWith(PinPath, StringComparison.Ordinal) ? PinPath + "***" : path);
    }

    private async Task<string> GetTextAsync(PlexCall call, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(call, cancellationToken).ConfigureAwait(false);
        return answer.IsSuccess ? answer.Body : throw Failure(call, answer.Status);
    }

    private async Task<(PlexAnswer Answer, TimeSpan? RetryAfter)> TryAsync(PlexCall call, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(CallLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var client = Create();
            using var request = Request(call);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            var body = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(either.Token).ConfigureAwait(false) : "";
            return (new PlexAnswer(response.StatusCode, body), response.Headers.RetryAfter?.Delta);
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ImportSourceUnavailableException(ImportFailureReason.Unreachable, $"{call.Server.Host} did not answer in time.", e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ImportSourceUnavailableException(ImportFailureReason.Unreachable, $"{call.Server.Host} is not reachable.", WithoutToken(e, call));
        }
        catch (InvalidOperationException)
        {
            // ReadAsStringAsync throws it for an unknown charset.
            throw BadResponse($"{call.Server.Host} sent no readable text for {PathOf(call.Relative)}.");
        }
    }

    private HttpClient Create()
    {
        var client = _http.Create(PlexNames.HttpClient);
        client.Timeout = Timeout.InfiniteTimeSpan;
        return client;
    }

    private static HttpRequestMessage Request(PlexCall call)
    {
        var request = new HttpRequestMessage(call.Method, new Uri(WithSlash(call.Server), call.Relative));
        if (!string.IsNullOrEmpty(call.Token))
            request.Headers.TryAddWithoutValidation("X-Plex-Token", call.Token);
        request.Headers.TryAddWithoutValidation("X-Plex-Product", "Snugshelf");
        request.Headers.TryAddWithoutValidation("X-Plex-Client-Identifier", call.ClientIdentifier ?? DefaultClientIdentifier);
        request.Headers.Accept.ParseAdd(call.Accept);
        if (call.Start is { } start && call.Size is { } size)
        {
            request.Headers.TryAddWithoutValidation("X-Plex-Container-Start", start.ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("X-Plex-Container-Size", size.ToString(CultureInfo.InvariantCulture));
        }
        if (call.JsonBody is { } body)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }

    private static Exception? WithoutToken(Exception e, PlexCall call) =>
        !string.IsNullOrEmpty(call.Token) && e.ToString().Contains(call.Token, StringComparison.Ordinal) ? null : e;

    private static Uri WithSlash(Uri server) =>
        server.AbsoluteUri.EndsWith('/') ? server : new Uri(server.AbsoluteUri + "/");
}
