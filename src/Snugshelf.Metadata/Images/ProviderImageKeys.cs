using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Images;

/// <summary>
/// Stored forms of provider images (D169 (13)): TMDB stores its image path (<c>/abc.jpg</c>, key <c>abc.jpg</c>), every
/// other provider its image key (<see cref="ProviderRules.ImageKeyPattern"/>). The cache path of a TMDB person photo
/// hashes the stored path as before; other providers hash <c>&lt;providerId&gt;:&lt;key&gt;</c>.
/// </summary>
public static class ProviderImageKeys
{
    /// <summary>The image key of a stored value, <c>null</c> when it is no valid stored image of <paramref name="providerId"/>.</summary>
    public static string? KeyOf(string providerId, string? stored)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId == TmdbIds.ProviderId)
            return TmdbClient.IsImagePath(stored) ? stored![1..] : null;
        return ProviderRules.IsValidImageKey(stored) ? stored : null;
    }

    /// <summary>The stored value of an image key, <c>null</c> when the key is not valid for <paramref name="providerId"/>.</summary>
    public static string? StoredOf(string providerId, string? key)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId == TmdbIds.ProviderId)
            return key is not null && TmdbClient.IsImagePath("/" + key) ? "/" + key : null;
        return ProviderRules.IsValidImageKey(key) ? key : null;
    }

    /// <summary>A stored person photo of <paramref name="providerId"/> that fits <c>Person.ProfilePath</c>.</summary>
    public static bool IsPersonPhoto(string providerId, string? stored) =>
        stored is { Length: > 0 and <= Person.MaxProfilePathLength } && KeyOf(providerId, stored) is not null;

    /// <summary>What the cache path of an image hashes: the stored TMDB path, else <c>&lt;providerId&gt;:&lt;key&gt;</c>.</summary>
    public static string CacheSource(string providerId, string stored)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        ArgumentNullException.ThrowIfNull(stored);
        return providerId == TmdbIds.ProviderId ? stored : providerId + ":" + stored;
    }
}
