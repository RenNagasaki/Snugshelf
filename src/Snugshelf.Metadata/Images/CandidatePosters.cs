using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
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

/// <summary>
/// Poster der Fix-Match-Kandidaten (D120, löst D64 hier ab): Snugshelf holt <c>w185</c> aus den Bildern des
/// Anbieters (<see cref="ProviderImageSources"/>, auch ohne Schlüssel) und reicht es durch, der
/// Browser spricht nie mit TMDB (CSP <c>img-src 'self'</c>). URL mit Bild-Token wie <c>/images/{id}</c>, signiert über den
/// TMDB-Pfad, nur für Admins (nur sie sehen Kandidaten). Pfad streng nach <see cref="TmdbPassThrough.IsImagePath"/> (SSRF).
/// Bytes kurz im Speicher, damit Blättern im Dialog TMDB nicht erneut fragt. Fotos von Personen (D124) laufen über dieselbe
/// Route, signiert über eine eigene Referenz (<see cref="ProfileUrlFor"/>), und gelten für jeden aktiven User: Die URL
/// bekommt nur, wer ein Item mit dieser Person sieht oder die Person auf einer Discover-Detailseite (D149).
/// Discover images (D127, D149) come in sizes per kind (<see cref="TmdbImageSizes"/>): the size is part of the signed
/// reference <c>tmdb-discover:{size}:{path}</c>, of the URL (<c>size=</c>) and of the cache key; <c>tmdb-discover:{path}</c> is w185.
/// Contract 1.4.0 (D169 (9), (13)): the URL methods take the provider id and the stored value; an image of another
/// provider gets its URL from <see cref="IProviderImageUrls"/> in the provider's default size.
/// </summary>
public sealed class CandidatePosters(
    IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, ProviderImageSources sources, IProviderImageUrls providerUrls, TimeProvider time)
{
    public const string PathInvalidCode = "image.path_invalid";

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    private readonly TmdbImageCache _cache = new();

    internal TmdbImageCache Cache => _cache;

    /// <summary>Relative URL (zu <c>Http:BaseUrl</c>) für das gespeicherte Poster <paramref name="stored"/> (TMDB: <c>/abc.jpg</c>), sonst <c>null</c>.</summary>
    public string? UrlFor(Guid userId, long tokenGeneration, string providerId, string? stored)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId != TmdbPassThrough.ProviderId)
            return OtherUrl(userId, tokenGeneration, providerId, stored);
        return TmdbPassThrough.IsImagePath(stored) ? TmdbPassThrough.Url(signer, userId, tokenGeneration, stored!, TmdbPassThrough.CandidateReference(stored!)) : null;
    }

    /// <summary>Relative URL für das Foto einer Person (<c>Person.ProfilePath</c>), sonst <c>null</c>.</summary>
    public string? ProfileUrlFor(Guid userId, long tokenGeneration, string providerId, string? stored)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        if (providerId != TmdbPassThrough.ProviderId)
            return OtherUrl(userId, tokenGeneration, providerId, stored);
        return TmdbPassThrough.IsImagePath(stored) ? TmdbPassThrough.Url(signer, userId, tokenGeneration, stored!, TmdbPassThrough.ProfileReference(stored!)) : null;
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
        if (providerId != TmdbPassThrough.ProviderId)
            return OtherUrl(userId, tokenGeneration, providerId, stored);
        return TmdbPassThrough.IsImagePath(stored) ? TmdbPassThrough.DiscoverUrl(signer, userId, tokenGeneration, stored!, size) : null;
    }

    /// <summary>The cache key of an image of <paramref name="providerId"/> in <paramref name="size"/>.</summary>
    public static string CacheKey(string providerId, string size, string stored) =>
        providerId == TmdbPassThrough.ProviderId ? size + stored : $"{providerId}:{size}:{stored}";

    private string? OtherUrl(Guid userId, long tokenGeneration, string providerId, string? stored) =>
        ProviderImageKeys.KeyOf(providerId, stored) is { } key ? providerUrls.UrlFor(userId, tokenGeneration, providerId, key) : null;

    /// <summary><paramref name="size"/> <c>null</c> is <c>w185</c>.</summary>
    public async Task<CandidatePosterResult> GetAsync(string name, string? size, string? token, CancellationToken cancellationToken)
    {
        var path = "/" + name;
        size ??= TmdbImageSizes.W185;
        if (!TmdbPassThrough.IsImagePath(path))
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
            var status = signer.VerifyProviderImage(token, TmdbPassThrough.DiscoverReference(size, path), user.TokenGeneration);
            if (size == TmdbImageSizes.W185)
            {
                if (status == MediaTokenStatus.Invalid && user.Role == UserRole.Admin)
                    status = signer.VerifyProviderImage(token, TmdbPassThrough.CandidateReference(path), user.TokenGeneration);
                if (status == MediaTokenStatus.Invalid)
                    status = signer.VerifyProviderImage(token, TmdbPassThrough.ProfileReference(path), user.TokenGeneration);
                if (status == MediaTokenStatus.Invalid)
                    status = signer.VerifyProviderImage(token, TmdbPassThrough.LegacyDiscoverReference(path), user.TokenGeneration);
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
        var key = CacheKey(TmdbPassThrough.ProviderId, size, path);
        if (_cache.Get(key, now) is { } cached)
            return new CandidatePosterResult(cached, StatusCodes.Status200OK);
        if (await FetchAsync(name, size, cancellationToken).ConfigureAwait(false) is not { } bytes)
            return CandidatePosterResult.Fail(StatusCodes.Status502BadGateway, Refresh.MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB did not deliver the poster.",
                ProblemText.Of("problems.metadata.provider_unavailable.tmdb_poster"));
        var poster = new CandidatePoster(bytes, path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg", now + CacheFor);
        _cache.Add(key, poster, now);
        return new CandidatePosterResult(poster, StatusCodes.Status200OK);

        static CandidatePosterResult Invalid() =>
            CandidatePosterResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid image token.");
    }

    /// <summary><c>null</c> when the provider is not registered, unreachable or has no such image.</summary>
    private async Task<byte[]?> FetchAsync(string key, string size, CancellationToken cancellationToken)
    {
        if (sources.Find(TmdbPassThrough.ProviderId) is not { } images)
            return null;
        try
        {
            return await images.GetAsync(key, size, cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException)
        {
            return null;
        }
    }
}
