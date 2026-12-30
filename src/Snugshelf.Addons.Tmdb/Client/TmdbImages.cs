using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// TMDB images by key: the key is the TMDB image path without its slash (<c>abc.jpg</c>). Works without an API key and asks
/// only the fixed image host. A redirect, an error status or more than <see cref="MaxBytes"/> is an outage.
/// </summary>
internal sealed partial class TmdbImages(IAddonHttpClients http, TmdbBudget budget) : IProviderImages
{
    public const string BaseAddress = "https://image.tmdb.org/t/p/";

    public const int MaxBytes = 10 * 1024 * 1024;

    public IReadOnlyList<string> Sizes { get; } = ["w185", "w300", "w780", "w1280", "h632"];

    public string? PhotoSize => "h632";

    /// <summary>A TMDB image path as TMDB delivers it (<c>/abc.jpg</c>): one file name, no folder.</summary>
    public static bool IsImagePath(string? path) => path is not null && ImagePath().IsMatch(path);

    /// <summary>The image key of a TMDB path, <c>null</c> when it is no valid path.</summary>
    public static string? KeyOf(string? path) => IsImagePath(path) ? path![1..] : null;

    public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(size);
        return !Sizes.Contains(size, StringComparer.Ordinal) || !IsImagePath("/" + key)
            ? Task.FromResult<byte[]?>(null)
            : budget.RunAsync<byte[]?>(TmdbCallKind.Request, async token => await DownloadAsync(key, size, token).ConfigureAwait(false), cancellationToken);
    }

    private async Task<byte[]> DownloadAsync(string key, string size, CancellationToken cancellationToken)
    {
        try
        {
            using var client = http.Create(TmdbNames.ImagesClient);
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseAddress}{size}/{key}");
            request.Headers.UserAgent.ParseAdd(TmdbClient.UserAgent);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new ProviderUnavailableException($"The TMDB image host answered {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > MaxBytes)
                throw TooLarge();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                    throw TooLarge();
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new ProviderUnavailableException("The TMDB image host is not reachable.");
        }
    }

    private static ProviderUnavailableException TooLarge() => new("The TMDB image is larger than 10 MiB.");

    [GeneratedRegex(@"^/[A-Za-z0-9_-]+\.(jpg|png)\z")]
    private static partial Regex ImagePath();
}
