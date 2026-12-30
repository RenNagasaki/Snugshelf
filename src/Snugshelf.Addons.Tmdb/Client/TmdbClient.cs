using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Addons.Abstractions.Settings;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// TMDB API v3 with the key from the setting <c>api-key</c>: a v3 key as <c>api_key</c>, a v4 read token (JWT) as bearer. Tries
/// three times on 429, 5xx, network errors and a try without an answer in <see cref="TryLimit"/>; waits <c>retry-delay</c>, then twice
/// that, or <c>Retry-After</c> up to 10 s. Every other failure, and a body that is not the expected JSON, is a
/// <see cref="ProviderUnavailableException"/>. A v3 key is part of the request address, so no exception and no log line carries
/// an address or an inner exception. Callers bound the whole call with <see cref="TmdbBudget"/>.
/// </summary>
internal sealed partial class TmdbClient
{
    public const string BaseAddress = "https://api.themoviedb.org/3/";

    public const string UserAgent = "Snugshelf";

    public static readonly TimeSpan TryLimit = TimeSpan.FromSeconds(15);

    public static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(10);

    private const int Attempts = 3;

    // Duplicate names would otherwise only fail later, at the first read of the object, with an ArgumentException.
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    private readonly IAddonHttpClients _http;
    private readonly string _apiKey;
    private readonly TimeSpan _retryDelay;
    private readonly TimeProvider _time;
    private readonly ILogger _log;

    public TmdbClient(IAddonHttpClients http, IAddonSettings settings, AddonContext context)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);
        _http = http;
        _apiKey = settings.Get<string>(TmdbNames.ApiKeySetting).Trim();
        _retryDelay = settings.Get<TimeSpan>(TmdbNames.RetryDelaySetting);
        _time = context.TimeProvider;
        _log = context.LoggerFactory.CreateLogger<TmdbClient>();
    }

    /// <summary>A key is set; without one every call is a <see cref="ProviderUnavailableException"/>.</summary>
    public bool IsConfigured => _apiKey.Length > 0;

    private bool IsBearer => _apiKey.StartsWith("eyJ", StringComparison.Ordinal);

    /// <summary>The JSON object at <paramref name="relative"/>, <c>null</c> on 404.</summary>
    private async Task<JsonObject?> GetAsync(string relative, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            throw new ProviderUnavailableException("TMDB is not configured.");
        for (var attempt = 1; ; attempt++)
        {
            string failure;
            TimeSpan? retryAfter = null;
            using (var limit = new CancellationTokenSource(TryLimit, _time))
            using (var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token))
            {
                try
                {
                    using var client = _http.Create(TmdbNames.ApiClient);
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    using var request = Request(relative);
                    using var response = await client.SendAsync(request, either.Token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return null;
                    if (response.IsSuccessStatusCode)
                        return await ReadAsync(response.Content, either.Token).ConfigureAwait(false);
                    failure = $"TMDB answered {(int)response.StatusCode}.";
                    if (response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500)
                        throw new ProviderUnavailableException(failure);
                    retryAfter = response.Headers.RetryAfter?.Delta;
                }
                catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    failure = e is OperationCanceledException ? "TMDB did not answer in time." : "TMDB is not reachable.";
                }
            }
            LogFailedTry(attempt, Attempts, failure);
            if (attempt >= Attempts)
                throw new ProviderUnavailableException(failure);
            await Task.Delay(RetryWait(attempt, retryAfter), _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private HttpRequestMessage Request(string relative)
    {
        var address = BaseAddress + relative;
        if (!IsBearer)
            address += (relative.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "api_key=" + Uri.EscapeDataString(_apiKey);
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (IsBearer)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd(UserAgent);
        return request;
    }

    private static async Task<JsonObject> ReadAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var body = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await JsonNode.ParseAsync(body, documentOptions: JsonOptions, cancellationToken: cancellationToken).ConfigureAwait(false) as JsonObject
                ?? throw Unexpected();
        }
        catch (JsonException)
        {
            throw Unexpected();
        }
    }

    private TimeSpan RetryWait(int attempt, TimeSpan? retryAfter) =>
        retryAfter is { } wait && wait > TimeSpan.Zero
            ? (wait > MaxRetryWait ? MaxRetryWait : wait)
            : _retryDelay * Math.Pow(2, attempt - 1);

    [LoggerMessage(Level = LogLevel.Debug, Message = "TMDB call failed, try {Attempt} of {Attempts}: {Failure}")]
    private partial void LogFailedTry(int attempt, int attempts, string failure);

    private static ProviderUnavailableException Unexpected() => new("TMDB answered with something other than the expected JSON.");

    /// <summary>The list <paramref name="name"/>, empty when missing; another JSON type is an unexpected answer.</summary>
    private static JsonArray Array(JsonObject? json, string name) => json?[name] switch
    {
        null => [],
        JsonArray list => list,
        _ => throw Unexpected(),
    };

    private static IEnumerable<JsonObject> Objects(JsonObject? json, string name) => Array(json, name).OfType<JsonObject>();

    /// <summary>The object <paramref name="name"/>, <c>null</c> when missing; another JSON type is an unexpected answer.</summary>
    private static JsonObject? Child(JsonObject? json, string name) => json?[name] switch
    {
        null => null,
        JsonObject child => child,
        _ => throw Unexpected(),
    };

    private static string? IdOf(JsonObject? json) => json?["id"] is JsonValue value ? value.ToString() : null;

    /// <summary>An id only as a positive number.</summary>
    private static string? NumericId(JsonObject json, string name = "id") =>
        json[name] is JsonValue id && id.GetValueKind() == JsonValueKind.Number && id.TryGetValue<long>(out var value) && value > 0
            ? value.ToString(CultureInfo.InvariantCulture)
            : null;

    private static string? Str(JsonObject? json, string name) =>
        json?[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String
        && value.GetValue<string>() is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static int? IntOf(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var number) ? number : null;

    private static int? Positive(JsonNode? node) => IntOf(node) is > 0 and var value ? value : null;

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    private static DateOnly? DateOf(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static int? DateYear(string? text) => DateOf(text)?.Year;

    /// <summary>0 to 100, <c>null</c> without votes.</summary>
    private static int? Rating(JsonObject json) =>
        Positive(json["vote_count"]) is not null && json["vote_average"] is JsonValue average && average.GetValueKind() == JsonValueKind.Number
            ? (int)Math.Round(average.GetValue<double>() * 10)
            : null;

    private static string? ImagePath(JsonObject json, string name) => Str(json, name) is { } path && TmdbImages.IsImagePath(path) ? path : null;

    /// <summary>Lower case, letters and digits only, without accents.</summary>
    public static string Normalize(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;
        var decomposed = title.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (char.IsLetterOrDigit(c))
                builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }
}
