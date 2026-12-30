using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// Job <c>anime-mapping</c> (D155 (j)): downloads the Fribb/anime-lists file (GitHub raw, at most <see cref="MaxBytes"/>) and stores
/// its pairs through <see cref="AnimeMappingStore"/>. A failed, broken or empty download fails the job with
/// <see cref="AnimeNames.DownloadFailed"/> and keeps the last good rows. Counter: mappings.
/// </summary>
internal sealed partial class AnimeMappingJob(IAddonHttpClients http, AnimeMappingStore store, AddonContext addon, ILogger<AnimeMappingJob> logger) : IAddonJobHandler
{
    public static readonly Uri SourceUrl = new("https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-full.json");

    public const long MaxBytes = 64L * 1024 * 1024;

    public static readonly TimeSpan DownloadLimit = TimeSpan.FromMinutes(5);

    public async Task RunAsync(IAddonJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var map = await DownloadAsync(cancellationToken).ConfigureAwait(false);
        await store.ReplaceAsync(map, cancellationToken).ConfigureAwait(false);
        LogStored(logger, map.Count);
        context.SetResult(new JsonObject { ["mappings"] = map.Count });
    }

    private async Task<IReadOnlyDictionary<int, AnimeTmdbId>> DownloadAsync(CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(DownloadLimit, addon.TimeProvider);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var client = http.Create(AnimeNames.MappingClient);
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var request = new HttpRequestMessage(HttpMethod.Get, SourceUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, either.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw Failed($"the server answered {(int)response.StatusCode}");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw Failed("the file is larger than allowed");
            await using var body = await response.Content.ReadAsStreamAsync(either.Token).ConfigureAwait(false);
            await using var limited = new LimitedStream(body, MaxBytes);
            var map = await AnimeMappingFile.ParseAsync(limited, either.Token).ConfigureAwait(false);
            return map.Count > 0 ? map : throw Failed("the file holds no TMDB id");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Failed(e switch
            {
                OperationCanceledException => "the server did not answer in time",
                InvalidDataException => "the file is larger than allowed",
                JsonException => "the file is no complete JSON array",
                _ => "the server is not reachable",
            });
        }
    }

    // The reason goes only to the log: the job keeps a code, and the exceptions of the HTTP client name the host.
    private AddonJobFailedException Failed(string reason)
    {
        LogFailed(logger, reason);
        return new AddonJobFailedException(AnimeNames.DownloadFailed);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Stored the anime mapping with {Count} TMDB ids")]
    private static partial void LogStored(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The anime mapping could not be downloaded, the stored one stays: {Reason}")]
    private static partial void LogFailed(ILogger logger, string reason);
}
