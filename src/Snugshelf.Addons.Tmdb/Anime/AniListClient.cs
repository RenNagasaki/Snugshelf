using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>An anime of a season as AniList lists it: titles, format (<c>TV</c>, <c>MOVIE</c>, ...) and start year.</summary>
internal sealed record AniListEntry(int Id, string? English, string? Romaji, string? Format, int? Year);

/// <summary>
/// The only access to AniList (<c>POST https://graphql.anilist.co</c>, D155 (j)): the anime of one season (type ANIME, not adult)
/// sorted by popularity, up to <see cref="MaxPages"/> pages of 50. AniList allows about 90 requests a minute and reports it in
/// <c>X-RateLimit-*</c>: at <c>X-RateLimit-Remaining: 0</c> paging stops with what it has and no call goes out before
/// <c>X-RateLimit-Reset</c>; a 429 blocks every call for its <c>Retry-After</c> (default one minute) and fails this one. Every
/// failure is a <see cref="ProviderUnavailableException"/> without an address or an inner exception.
/// </summary>
internal sealed class AniListClient(IAddonHttpClients http, AddonContext context)
{
    public static readonly Uri Endpoint = new("https://graphql.anilist.co");

    public static readonly TimeSpan PageLimit = TimeSpan.FromSeconds(20);

    public const int MaxPages = 4;

    public const long MaxBytes = 4 * 1024 * 1024;

    private const int PerPage = 50;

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

    private static readonly TimeSpan DefaultBackoff = TimeSpan.FromMinutes(1);

    // Duplicate names would otherwise only fail later, at the first read of the object, with an ArgumentException.
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    private readonly TimeProvider _time = context.TimeProvider;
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
            if (_time.GetUtcNow() < BlockedUntil)
            {
                if (page == 1)
                    throw new ProviderUnavailableException("AniList asked to wait.");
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
        using var limit = new CancellationTokenSource(PageLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var client = http.Create(AnimeNames.AniListClient);
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var request = Request(season, page);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                Block(_time.GetUtcNow() + RetryAfter(response));
            if (!response.IsSuccessStatusCode)
                throw new ProviderUnavailableException($"AniList answered {(int)response.StatusCode}.");
            ReadRateLimit(response);
            await using var body = await response.Content.ReadAsStreamAsync(either.Token).ConfigureAwait(false);
            await using var limited = new LimitedStream(body, MaxBytes);
            return Parse(await JsonNode.ParseAsync(limited, documentOptions: JsonOptions, cancellationToken: either.Token).ConfigureAwait(false));
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ProviderUnavailableException(e switch
            {
                OperationCanceledException => "AniList did not answer in time.",
                InvalidDataException => "The answer of AniList is larger than allowed.",
                JsonException => "AniList answered no JSON.",
                _ => "AniList is not reachable.",
            });
        }
    }

    private static HttpRequestMessage Request(AnimeSeason season, int page)
    {
        var body = new JsonObject
        {
            ["query"] = Query,
            ["variables"] = new JsonObject { ["season"] = season.Season, ["year"] = season.Year, ["page"] = page, ["perPage"] = PerPage },
        };
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static (List<AniListEntry> Entries, bool HasNext) Parse(JsonNode? json)
    {
        var page = Child(Child(json, "data"), "Page") ?? throw new ProviderUnavailableException("AniList answered without data.");
        var entries = new List<AniListEntry>();
        foreach (var media in (page["media"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (IntOf(media["id"]) is not { } id)
                continue;
            var title = Child(media, "title");
            entries.Add(new AniListEntry(id, Text(title?["english"]), Text(title?["romaji"]), Text(media["format"]),
                IntOf(Child(media, "startDate")?["year"]) ?? IntOf(media["seasonYear"])));
        }
        var hasNext = Child(page, "pageInfo")?["hasNextPage"] is JsonValue next && next.GetValueKind() == JsonValueKind.True;
        return (entries, hasNext);
    }

    private TimeSpan RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta;
        if (response.Headers.RetryAfter?.Date is { } date && date > _time.GetUtcNow())
            return date - _time.GetUtcNow();
        return DefaultBackoff;
    }

    private void ReadRateLimit(HttpResponseMessage response)
    {
        if (Header(response, "X-RateLimit-Remaining") is not { } remaining || remaining > 0)
            return;
        var until = Header(response, "X-RateLimit-Reset") is { } reset && reset > 0
            ? DateTimeOffset.FromUnixTimeSeconds(reset)
            : _time.GetUtcNow() + DefaultBackoff;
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

    private static JsonObject? Child(JsonNode? json, string name) => (json as JsonObject)?[name] as JsonObject;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } text ? text : null;

    private static int? IntOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number) ? number : null;
}
