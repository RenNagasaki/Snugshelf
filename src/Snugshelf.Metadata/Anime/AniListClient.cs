using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Snugshelf.Metadata.Anime;

/// <summary>An anime of the current season as AniList lists it: titles, format (<c>TV</c>, <c>MOVIE</c>, ...) and start year.</summary>
public sealed record AniListEntry(int Id, string? English, string? Romaji, string? Format, int? Year);

/// <summary>AniList refused or could not be reached; the caller answers 503 <c>metadata.provider_unavailable</c>.</summary>
public sealed class AniListUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The only access to AniList (<c>POST https://graphql.anilist.co</c>, D155 (j)), named <see cref="HttpClient"/>
/// <see cref="HttpClientName"/>: the anime of one season (type ANIME, not adult) sorted by popularity, up to
/// <see cref="MaxPages"/> pages of 50. AniList allows about 90 requests a minute and reports it in <c>X-RateLimit-*</c>:
/// at <c>X-RateLimit-Remaining: 0</c> paging stops with what it has and no call goes out before <c>X-RateLimit-Reset</c>;
/// a 429 blocks every call for its <c>Retry-After</c> (default one minute) and fails this one.
/// </summary>
public sealed class AniListClient(IHttpClientFactory http, TimeProvider time)
{
    public const string HttpClientName = "anilist";

    public static readonly Uri Endpoint = new("https://graphql.anilist.co");

    public const int MaxPages = 4;

    private const int PerPage = 50;

    private const long MaxBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan DefaultBackoff = TimeSpan.FromMinutes(1);

    private const string Query = """
        query ($season: MediaSeason, $year: Int, $page: Int, $perPage: Int) {
          Page(page: $page, perPage: $perPage) {
            pageInfo { hasNextPage }
            media(type: ANIME, season: $season, seasonYear: $year, sort: POPULARITY_DESC, isAdult: false) {
              id format title { english romaji } startDate { year } seasonYear
            }
          }
        }
        """;

    private readonly Lock _gate = new();
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;

    /// <summary>Until when no request goes out (after a 429 or an exhausted rate limit).</summary>
    public DateTimeOffset BlockedUntil
    {
        get
        {
            lock (_gate)
                return _blockedUntil;
        }
    }

    public async Task<IReadOnlyList<AniListEntry>> SeasonAsync(AnimeSeason season, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(season);
        var entries = new List<AniListEntry>();
        for (var page = 1; page <= MaxPages; page++)
        {
            if (time.GetUtcNow() < BlockedUntil)
            {
                if (page == 1)
                    throw new AniListUnavailableException("AniList asked to wait.");
                break;
            }
            var (pageEntries, hasNext) = await PageAsync(season, page, cancellationToken).ConfigureAwait(false);
            entries.AddRange(pageEntries);
            if (!hasNext)
                break;
        }
        return entries;
    }

    private async Task<(List<AniListEntry> Entries, bool HasNext)> PageAsync(AnimeSeason season, int page, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["query"] = Query,
            ["variables"] = new JsonObject { ["season"] = season.Season, ["year"] = season.Year, ["page"] = page, ["perPage"] = PerPage },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Block(time.GetUtcNow() + RetryAfter(response));
                throw new AniListUnavailableException("AniList answered 429.");
            }
            if (!response.IsSuccessStatusCode)
                throw new AniListUnavailableException($"AniList answered {(int)response.StatusCode}.");
            ReadRateLimit(response);
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new AniListUnavailableException("AniList answer too large.");
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (text.Length > MaxBytes)
                throw new AniListUnavailableException("AniList answer too large.");
            return Parse(text);
        }
        catch (HttpRequestException e)
        {
            throw new AniListUnavailableException("AniList is not reachable.", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AniListUnavailableException("AniList did not answer in time.", e);
        }
        catch (JsonException e)
        {
            throw new AniListUnavailableException("AniList answered no JSON.", e);
        }
    }

    internal static (List<AniListEntry> Entries, bool HasNext) Parse(string text)
    {
        var json = JsonNode.Parse(text) as JsonObject;
        var pageNode = json?["data"]?["Page"] as JsonObject ?? throw new AniListUnavailableException("AniList answered without data.");
        var entries = new List<AniListEntry>();
        foreach (var media in (pageNode["media"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (IntOf(media["id"]) is not { } id)
                continue;
            var title = media["title"] as JsonObject;
            entries.Add(new AniListEntry(id, Text(title?["english"]), Text(title?["romaji"]), Text(media["format"]),
                IntOf(media["startDate"]?["year"]) ?? IntOf(media["seasonYear"])));
        }
        var hasNext = pageNode["pageInfo"]?["hasNextPage"] is JsonValue next && next.GetValueKind() == JsonValueKind.True;
        return (entries, hasNext);
    }

    private TimeSpan RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta;
        if (response.Headers.RetryAfter?.Date is { } date && date > time.GetUtcNow())
            return date - time.GetUtcNow();
        return DefaultBackoff;
    }

    private void ReadRateLimit(HttpResponseMessage response)
    {
        if (Header(response, "X-RateLimit-Remaining") is not { } remaining || remaining > 0)
            return;
        var until = Header(response, "X-RateLimit-Reset") is { } reset && reset > 0
            ? DateTimeOffset.FromUnixTimeSeconds(reset)
            : time.GetUtcNow() + DefaultBackoff;
        Block(until);
    }

    private void Block(DateTimeOffset until)
    {
        lock (_gate)
        {
            if (until > _blockedUntil)
                _blockedUntil = until;
        }
    }

    private static long? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
        && long.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } text ? text : null;

    private static int? IntOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number) ? number : null;
}
