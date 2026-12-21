using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>
/// TMDB images by key (D169 (9)): the key is the TMDB image path without its slash (<c>abc.jpg</c>), the sizes are the
/// ones the TMDB image routes serve. Downloads only through <see cref="SafeDownloader"/>; a refused download is an outage.
/// Shared by the built-in TMDB metadata and catalogue providers.
/// </summary>
public sealed class TmdbProviderImages(SafeDownloader downloader) : IProviderImages
{
    public IReadOnlyList<string> Sizes { get; } = [TmdbImageSizes.W185, TmdbImageSizes.W300, TmdbImageSizes.W780, TmdbImageSizes.W1280];

    public async Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(size);
        if (!Sizes.Contains(size, StringComparer.Ordinal) || ProviderImageKeys.StoredOf(TmdbIds.ProviderId, key) is not { } path)
            return null;
        try
        {
            return await downloader.DownloadAsync(new Uri(CandidatePosters.BaseUri, size + path), cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadRejectedException e)
        {
            throw new ProviderUnavailableException("TMDB did not deliver the image.", e);
        }
    }
}
