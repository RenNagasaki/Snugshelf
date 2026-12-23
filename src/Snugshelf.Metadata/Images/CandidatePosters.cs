using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;
using Snugshelf.Core.Problems;

namespace Snugshelf.Metadata.Images;

/// <summary>Ein Poster eines Fix-Match-Kandidaten, wie TMDB es geliefert hat.</summary>
public sealed record CandidatePoster(byte[] Bytes, string ContentType, DateTimeOffset ExpiresAt);

public sealed record CandidatePosterResult(CandidatePoster? Poster, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static CandidatePosterResult Fail(int status, string code, string message) => new(null, status, code, message);

    public static CandidatePosterResult Fail(int status, string code, string message, ProblemText? text) => new(null, status, code, message, text);
}

/// <summary>Kind of a TMDB image Snugshelf passes through; it decides the sizes a URL may be signed for.</summary>
public enum TmdbImageKind
{
    Poster,
    Backdrop,
    Profile,
}

/// <summary>TMDB image sizes the pass-through serves (<c>image.tmdb.org/t/p/{size}</c>) and which fit which kind.</summary>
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
/// Poster der Fix-Match-Kandidaten (D120, löst D64 hier ab): Snugshelf lädt <c>w185</c> von TMDB und reicht es durch, der
/// Browser spricht nie mit TMDB (CSP <c>img-src 'self'</c>). URL mit Bild-Token wie <c>/images/{id}</c>, signiert über den
/// TMDB-Pfad, nur für Admins (nur sie sehen Kandidaten). Pfad streng nach <see cref="TmdbClient.IsImagePath"/> (SSRF).
/// Bytes kurz im Speicher, damit Blättern im Dialog TMDB nicht erneut fragt. Fotos von Personen (D124) laufen über dieselbe
/// Route, signiert über eine eigene Referenz (<see cref="ProfileUrlFor"/>), und gelten für jeden aktiven User: Die URL
/// bekommt nur, wer ein Item mit dieser Person sieht oder die Person auf einer Discover-Detailseite (D149).
/// Discover images (D127, D149) come in sizes per kind (<see cref="TmdbImageSizes"/>): the size is part of the signed
/// reference <c>tmdb-discover:{size}:{path}</c>, of the URL (<c>size=</c>) and of the cache key; <c>tmdb-discover:{path}</c> is w185.
/// Contract 1.4.0 (D169 (9), (13)): the URL methods take the provider id and the stored value; an image of another
/// provider gets its URL from <see cref="IProviderImageUrls"/> in the provider's default size.
/// </summary>
public sealed class CandidatePosters(
    IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, SafeDownloader downloader, IProviderImageUrls providerUrls, TimeProvider time)
{
    public const string PathInvalidCode = "image.path_invalid";

    public static readonly Uri BaseUri = new("https://image.tmdb.org/t/p/");

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    private readonly TmdbImageCache _cache = new();

    internal TmdbImageCache Cache => _cache;

    /// <summary>Relative URL (zu <c>Http:BaseUrl</c>) für das gespeicherte Poster <paramref name="stored"/> (TMDB: <c>/abc.jpg</c>), sonst <c>null</c>.</summary>
    public string? UrlFor(Guid userId, long tokenGeneration, string providerId, string? stored)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId != TmdbIds.ProviderId)
            return OtherUrl(userId, tokenGeneration, providerId, stored);
        return TmdbClient.IsImagePath(stored) ? Url(stored!, signer.SignProviderImage(userId, tokenGeneration, Reference(stored!)), null) : null;
    }

    /// <summary>Relative URL für das Foto einer Person (<c>Person.ProfilePath</c>), sonst <c>null</c>.</summary>
    public string? ProfileUrlFor(Guid userId, long tokenGeneration, string providerId, string? stored)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId != TmdbIds.ProviderId)
            return OtherUrl(userId, tokenGeneration, providerId, stored);
        return TmdbClient.IsImagePath(stored) ? Url(stored!, signer.SignProviderImage(userId, tokenGeneration, ProfileReference(stored!)), null) : null;
    }

    /// <summary>Relative URL für ein Poster aus Discover (D127) in <c>w185</c>, für jeden aktiven User wie <see cref="ProfileUrlFor"/>.</summary>
    public string? DiscoverUrlFor(Guid userId, long tokenGeneration, string providerId, string? stored) =>
        DiscoverUrlFor(userId, tokenGeneration, providerId, stored, TmdbImageKind.Poster, TmdbImageSizes.W185);

    /// <summary>
    /// Relative URL for a Discover image of <paramref name="kind"/> in <paramref name="size"/>, which must fit the kind; another
    /// provider's image comes in its default size.
    /// </summary>
    public string? DiscoverUrlFor(Guid userId, long tokenGeneration, string providerId, string? stored, TmdbImageKind kind, string size)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        ArgumentNullException.ThrowIfNull(size);
        if (!TmdbImageSizes.Fits(kind, size))
            throw new ArgumentOutOfRangeException(nameof(size), size, $"{size} is no size for a {kind} image.");
        if (providerId != TmdbIds.ProviderId)
            return OtherUrl(userId, tokenGeneration, providerId, stored);
        return TmdbClient.IsImagePath(stored) ? TmdbUrl(signer, userId, tokenGeneration, stored!, size) : null;
    }

    /// <summary>The signed pass-through URL of the TMDB image <paramref name="path"/> in <paramref name="size"/> (any known size).</summary>
    internal static string TmdbUrl(IMediaUrlSigner signer, Guid userId, long tokenGeneration, string path, string size) =>
        Url(path, signer.SignProviderImage(userId, tokenGeneration, DiscoverReference(size, path)), size);

    /// <summary>The cache key of an image of <paramref name="providerId"/> in <paramref name="size"/>.</summary>
    public static string CacheKey(string providerId, string size, string stored) =>
        providerId == TmdbIds.ProviderId ? size + stored : $"{providerId}:{size}:{stored}";

    private string? OtherUrl(Guid userId, long tokenGeneration, string providerId, string? stored) =>
        ProviderImageKeys.KeyOf(providerId, stored) is { } key ? providerUrls.UrlFor(userId, tokenGeneration, providerId, key) : null;

    private static string Url(string path, string token, string? size) =>
        $"api/v1/images/tmdb{path}?st={Uri.EscapeDataString(token)}" + (size is null ? "" : $"&size={size}");

    /// <summary><paramref name="size"/> <c>null</c> is <c>w185</c>.</summary>
    public async Task<CandidatePosterResult> GetAsync(string name, string? size, string? token, CancellationToken cancellationToken)
    {
        var path = "/" + name;
        size ??= TmdbImageSizes.W185;
        if (!TmdbClient.IsImagePath(path))
            return CandidatePosterResult.Fail(StatusCodes.Status400BadRequest, PathInvalidCode, "The poster name is a TMDB file name like abc.jpg.",
                ProblemText.Of("problems.image.path_invalid.poster_name"));
        if (!TmdbImageSizes.IsKnown(size))
            return CandidatePosterResult.Fail(StatusCodes.Status400BadRequest, PathInvalidCode, "size is w185, w300, w780 or w1280.",
                ProblemText.Of("problems.image.path_invalid.size", ("allowed", "w185, w300, w780, w1280")));
        if (signer.ReadImageToken(token) is not { } info)
            return Invalid();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId)
                .Select(u => new { u.TokenGeneration, u.Disabled, u.Role }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (user is null || user.Disabled)
                return Invalid();
            var status = signer.VerifyProviderImage(token, DiscoverReference(size, path), user.TokenGeneration);
            if (size == TmdbImageSizes.W185)
            {
                if (status == MediaTokenStatus.Invalid && user.Role == UserRole.Admin)
                    status = signer.VerifyProviderImage(token, Reference(path), user.TokenGeneration);
                if (status == MediaTokenStatus.Invalid)
                    status = signer.VerifyProviderImage(token, ProfileReference(path), user.TokenGeneration);
                if (status == MediaTokenStatus.Invalid)
                    status = signer.VerifyProviderImage(token, LegacyDiscoverReference(path), user.TokenGeneration);
            }
            switch (status)
            {
                case MediaTokenStatus.Valid:
                    break;
                case MediaTokenStatus.Expired:
                    return CandidatePosterResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenExpiredCode, "The image token has expired, fetch fresh URLs.");
                default:
                    return Invalid();
            }
        }

        var now = time.GetUtcNow();
        var key = CacheKey(TmdbIds.ProviderId, size, path);
        if (_cache.Get(key, now) is { } cached)
            return new CandidatePosterResult(cached, StatusCodes.Status200OK);
        byte[] bytes;
        try
        {
            bytes = await downloader.DownloadAsync(new Uri(BaseUri, size + path), cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadRejectedException)
        {
            return CandidatePosterResult.Fail(StatusCodes.Status502BadGateway, Refresh.MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB did not deliver the poster.",
                ProblemText.Of("problems.metadata.provider_unavailable.tmdb_poster"));
        }
        var poster = new CandidatePoster(bytes, path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg", now + CacheFor);
        _cache.Add(key, poster, now);
        return new CandidatePosterResult(poster, StatusCodes.Status200OK);

        static CandidatePosterResult Invalid() =>
            CandidatePosterResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid image token.");
    }

    private static string Reference(string path) => "tmdb:" + path;

    private static string ProfileReference(string path) => "tmdb-profile:" + path;

    private static string DiscoverReference(string size, string path) => $"tmdb-discover:{size}:{path}";

    private static string LegacyDiscoverReference(string path) => "tmdb-discover:" + path;
}
