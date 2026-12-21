using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Security;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Images;

/// <summary>
/// Signed URLs of provider images (D169 (9)). TMDB keeps its pass-through <c>/api/v1/images/tmdb/{name}</c>; every other
/// provider goes through <c>/api/v1/images/provider/{providerId}/{key}</c> signed over
/// <c>provider-image:&lt;providerId&gt;:&lt;size&gt;:&lt;key&gt;</c>. Without a size the provider's first size counts.
/// </summary>
public interface IProviderImageUrls
{
    /// <summary>
    /// The relative URL (to <c>Http:BaseUrl</c>) of image <paramref name="key"/> of <paramref name="providerId"/>; <c>null</c>
    /// for an invalid key, a provider without images or a size it does not serve.
    /// </summary>
    string? UrlFor(Guid userId, long tokenGeneration, string providerId, string? key, string? size = null);
}

/// <summary>The images of a provider id: the metadata provider's, else the catalogue provider's of the same id.</summary>
public sealed class ProviderImageSources(IMetadataProviders metadata, ICatalogueProviders catalogue)
{
    public IProviderImages? Find(string providerId)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        return metadata.Find(providerId)?.Images ?? catalogue.Find(providerId)?.Images;
    }
}

public sealed class ProviderImageUrls(IMediaUrlSigner signer, ProviderImageSources sources) : IProviderImageUrls
{
    /// <summary>The signed reference of a generic provider image.</summary>
    public static string Reference(string providerId, string size, string key) => $"provider-image:{providerId}:{size}:{key}";

    public string? UrlFor(Guid userId, long tokenGeneration, string providerId, string? key, string? size = null)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId == TmdbIds.ProviderId)
        {
            size ??= TmdbImageSizes.W185;
            return TmdbImageSizes.IsKnown(size) && ProviderImageKeys.StoredOf(providerId, key) is { } path
                ? CandidatePosters.TmdbUrl(signer, userId, tokenGeneration, path, size)
                : null;
        }
        if (!ProviderRules.IsValidImageKey(key) || sources.Find(providerId) is not { Sizes: { Count: > 0 } sizes })
            return null;
        size ??= sizes[0];
        if (!sizes.Contains(size, StringComparer.Ordinal))
            return null;
        var token = signer.SignProviderImage(userId, tokenGeneration, Reference(providerId, size, key!));
        return $"api/v1/images/provider/{Uri.EscapeDataString(providerId)}/{Uri.EscapeDataString(key!)}?st={Uri.EscapeDataString(token)}&size={Uri.EscapeDataString(size)}";
    }
}
