using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Images;

/// <summary>
/// Person photos in the image cache (D162): TMDB <see cref="TmdbSize"/> downloaded once per profile path and stored
/// content-addressed by <see cref="ImageStore.PersonPhotoPathFor"/>. Used by the refresh prefetch and the lazy photo route.
/// </summary>
public sealed class PersonPhotoFiles(ImageStore store, SafeDownloader downloader)
{
    public const string TmdbSize = "h632";

    public static bool IsProfilePath(string? path) => path is { Length: > 0 and <= Person.MaxProfilePathLength } && TmdbClient.IsImagePath(path);

    /// <summary>
    /// The photo when its file is in the cache, with <paramref name="knownBlurHash"/> or else the BlurHash read from the file;
    /// <c>null</c> when the file is missing or not readable. Never touches the network.
    /// </summary>
    public async Task<StoredImage?> CachedAsync(string profilePath, string? knownBlurHash, CancellationToken cancellationToken)
    {
        var relative = ImageStore.PersonPhotoPathFor(profilePath);
        if (!store.Exists(relative))
            return null;
        var blurHash = knownBlurHash ?? await store.BlurHashOfAsync(relative, cancellationToken).ConfigureAwait(false);
        return blurHash is null ? null : new StoredImage(relative, blurHash);
    }

    /// <summary>
    /// Downloads the photo from TMDB and stores it; <c>null</c> when TMDB delivered no readable image.
    /// Throws <see cref="DownloadRejectedException"/> when the download fails.
    /// </summary>
    public async Task<StoredImage?> DownloadAsync(string profilePath, CancellationToken cancellationToken)
    {
        var data = await downloader.DownloadAsync(new Uri(CandidatePosters.BaseUri, TmdbSize + profilePath), cancellationToken).ConfigureAwait(false);
        return await store.StorePersonPhotoAsync(profilePath, data, cancellationToken).ConfigureAwait(false);
    }
}
