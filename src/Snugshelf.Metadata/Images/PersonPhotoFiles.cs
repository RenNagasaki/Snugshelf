using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Metadata.Http;

namespace Snugshelf.Metadata.Images;

/// <summary>
/// Person photos in the image cache (D162): downloaded once per stored photo and stored content-addressed by
/// <see cref="ImageStore.PersonPhotoPathFor"/>. The bytes come from the provider's <see cref="IProviderImages"/> in
/// its <see cref="IProviderImages.PhotoSize"/>, else in its first size (D169 (13)), also while the provider is inactive.
/// Used by the refresh prefetch and the lazy photo route.
/// </summary>
public sealed class PersonPhotoFiles(ImageStore store, ProviderImageSources sources)
{
    /// <summary>A stored photo of <paramref name="providerId"/> that fits <c>Person.ProfilePath</c>.</summary>
    public static bool IsProfilePath(string providerId, string? stored) => ProviderImageKeys.IsPersonPhoto(providerId, stored);

    /// <summary>
    /// The photo when its file is in the cache, with <paramref name="knownBlurHash"/> or else the BlurHash read from the file;
    /// <c>null</c> when the file is missing or not readable. Never touches the network.
    /// </summary>
    public async Task<StoredImage?> CachedAsync(string providerId, string stored, string? knownBlurHash, CancellationToken cancellationToken)
    {
        var relative = ImageStore.PersonPhotoPathFor(providerId, stored);
        if (!store.Exists(relative))
            return null;
        var blurHash = knownBlurHash ?? await store.BlurHashOfAsync(relative, cancellationToken).ConfigureAwait(false);
        return blurHash is null ? null : new StoredImage(relative, blurHash);
    }

    /// <summary>
    /// Downloads the photo and stores it; <c>null</c> when the provider delivered no readable image.
    /// Throws <see cref="DownloadRejectedException"/> when the provider is unavailable or serves no images at this start.
    /// </summary>
    public async Task<StoredImage?> DownloadAsync(string providerId, string stored, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        ArgumentNullException.ThrowIfNull(stored);
        if (ProviderImageKeys.KeyOf(providerId, stored) is not { } key)
            return null;
        if (sources.Find(providerId) is not { Sizes: { Count: > 0 } sizes } images)
            throw new DownloadRejectedException($"Provider {providerId} serves no images at this start.");
        byte[]? data;
        try
        {
            data = await images.GetAsync(key, images.PhotoSize ?? sizes[0], cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException e)
        {
            throw new DownloadRejectedException($"Provider {providerId} did not deliver the photo: {e.Message}", e);
        }
        if (data is null)
            return null;
        return await store.StorePersonPhotoAsync(providerId, stored, data, cancellationToken).ConfigureAwait(false);
    }
}
