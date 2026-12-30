using System.Text.RegularExpressions;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Security;

namespace Snugshelf.Metadata.Images;

/// <summary>Kind of a TMDB image Snugshelf passes through; it decides the sizes a URL may be signed for.</summary>
public enum TmdbImageKind
{
    Poster,
    Backdrop,
    Profile,
}

/// <summary>Image sizes <c>/images/tmdb/{name}</c> serves and which fit which kind.</summary>
public static class TmdbImageSizes
{
    public const string W185 = "w185";
    public const string W300 = "w300";
    public const string W780 = "w780";
    public const string W1280 = "w1280";

    public static bool IsKnown(string? size) => size is W185 or W300 or W780 or W1280;

    public static bool Fits(TmdbImageKind kind, string size) => kind switch
    {
        TmdbImageKind.Backdrop => size is W300 or W780 or W1280,
        TmdbImageKind.Poster => size is W185 or W780,
        _ => size is W185,
    };
}

/// <summary>
/// What clients and stored rows know about <c>GET /images/tmdb/{name}</c>: the provider it belongs to, the stored form
/// <c>/abc.jpg</c>, the signed references and the URL. The bytes come from the images of that provider.
/// </summary>
public static partial class TmdbPassThrough
{
    public static readonly string ProviderId = ReservedProviders.All.Single(p => p.AddonId == ReservedProviders.TmdbAddonId).Id;

    /// <summary>A stored TMDB image: only a file name, no directory (SSRF).</summary>
    public static bool IsImagePath(string? path) => path is not null && ImagePathPattern().IsMatch(path);

    /// <summary>The poster of a match candidate, admins only.</summary>
    internal static string CandidateReference(string path) => "tmdb:" + path;

    internal static string ProfileReference(string path) => "tmdb-profile:" + path;

    internal static string DiscoverReference(string size, string path) => $"tmdb-discover:{size}:{path}";

    /// <summary>The Discover reference from before sizes existed; it stands for <c>w185</c>.</summary>
    internal static string LegacyDiscoverReference(string path) => "tmdb-discover:" + path;

    /// <summary>The URL (relative to <c>Http:BaseUrl</c>) of <paramref name="path"/> with a token over <paramref name="reference"/>.</summary>
    internal static string Url(IMediaUrlSigner signer, Guid userId, long tokenGeneration, string path, string reference, string? size = null) =>
        $"api/v1/images/tmdb{path}?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, reference))}" + (size is null ? "" : $"&size={size}");

    /// <summary>The URL of <paramref name="path"/> in <paramref name="size"/> (any known size) for every active user.</summary>
    internal static string DiscoverUrl(IMediaUrlSigner signer, Guid userId, long tokenGeneration, string path, string size) =>
        Url(signer, userId, tokenGeneration, path, DiscoverReference(size, path), size);

    [GeneratedRegex("^/[A-Za-z0-9_-]+\\.(jpg|png)$")]
    private static partial Regex ImagePathPattern();
}
