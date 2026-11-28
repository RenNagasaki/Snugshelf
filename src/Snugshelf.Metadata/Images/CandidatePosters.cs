using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.Metadata.Images;

/// <summary>Ein Poster eines Fix-Match-Kandidaten, wie TMDB es geliefert hat.</summary>
public sealed record CandidatePoster(byte[] Bytes, string ContentType, DateTimeOffset ExpiresAt);

public sealed record CandidatePosterResult(CandidatePoster? Poster, int Status, string? Code = null, string? Message = null)
{
    public static CandidatePosterResult Fail(int status, string code, string message) => new(null, status, code, message);
}

/// <summary>
/// Poster der Fix-Match-Kandidaten (D120, löst D64 hier ab): Snugshelf lädt <c>w185</c> von TMDB und reicht es durch, der
/// Browser spricht nie mit TMDB (CSP <c>img-src 'self'</c>). URL mit Bild-Token wie <c>/images/{id}</c>, signiert über den
/// TMDB-Pfad, nur für Admins (nur sie sehen Kandidaten). Pfad streng nach <see cref="TmdbClient.IsImagePath"/> (SSRF).
/// Bytes kurz im Speicher, damit Blättern im Dialog TMDB nicht erneut fragt. Fotos von Personen (D124) laufen über dieselbe
/// Route, signiert über eine eigene Referenz (<see cref="ProfileUrlFor"/>), und gelten für jeden aktiven User: Die URL
/// bekommt nur, wer ein Item mit dieser Person sieht.
/// </summary>
public sealed class CandidatePosters(
    IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, SafeDownloader downloader, TimeProvider time)
{
    public const string PathInvalidCode = "image.path_invalid";

    public static readonly Uri BaseUri = new("https://image.tmdb.org/t/p/w185");

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private const int MaxCached = 200;

    private readonly ConcurrentDictionary<string, CandidatePoster> _cache = new(StringComparer.Ordinal);

    /// <summary>Relative URL (zu <c>Http:BaseUrl</c>) für <paramref name="posterPath"/> (<c>/abc.jpg</c>), sonst <c>null</c>.</summary>
    public string? UrlFor(Guid userId, long tokenGeneration, string? posterPath) =>
        TmdbClient.IsImagePath(posterPath)
            ? $"api/v1/images/tmdb{posterPath}?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, Reference(posterPath!)))}"
            : null;

    /// <summary>Relative URL für das Foto einer Person (<c>Person.ProfilePath</c>), sonst <c>null</c>.</summary>
    public string? ProfileUrlFor(Guid userId, long tokenGeneration, string? profilePath) =>
        TmdbClient.IsImagePath(profilePath)
            ? $"api/v1/images/tmdb{profilePath}?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, ProfileReference(profilePath!)))}"
            : null;

    /// <summary>Relative URL für ein Poster aus Discover (D127), für jeden aktiven User wie <see cref="ProfileUrlFor"/>.</summary>
    public string? DiscoverUrlFor(Guid userId, long tokenGeneration, string? posterPath) =>
        TmdbClient.IsImagePath(posterPath)
            ? $"api/v1/images/tmdb{posterPath}?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, DiscoverReference(posterPath!)))}"
            : null;

    public async Task<CandidatePosterResult> GetAsync(string name, string? token, CancellationToken cancellationToken)
    {
        var path = "/" + name;
        if (!TmdbClient.IsImagePath(path))
            return CandidatePosterResult.Fail(StatusCodes.Status400BadRequest, PathInvalidCode, "The poster name is a TMDB file name like abc.jpg.");
        if (signer.ReadImageToken(token) is not { } info)
            return Invalid();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId)
                .Select(u => new { u.TokenGeneration, u.Disabled, u.Role }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (user is null || user.Disabled)
                return Invalid();
            var status = user.Role == UserRole.Admin ? signer.VerifyProviderImage(token, Reference(path), user.TokenGeneration) : MediaTokenStatus.Invalid;
            if (status == MediaTokenStatus.Invalid)
                status = signer.VerifyProviderImage(token, ProfileReference(path), user.TokenGeneration);
            if (status == MediaTokenStatus.Invalid)
                status = signer.VerifyProviderImage(token, DiscoverReference(path), user.TokenGeneration);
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
        if (_cache.TryGetValue(path, out var cached) && cached.ExpiresAt > now)
            return new CandidatePosterResult(cached, StatusCodes.Status200OK);
        byte[] bytes;
        try
        {
            bytes = await downloader.DownloadAsync(new Uri(BaseUri + path), cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadRejectedException)
        {
            return CandidatePosterResult.Fail(StatusCodes.Status502BadGateway, Refresh.MetadataRefreshJobHandler.ProviderUnavailableNotice, "TMDB did not deliver the poster.");
        }
        var poster = new CandidatePoster(bytes, path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg", now + CacheFor);
        if (_cache.Count >= MaxCached)
        {
            foreach (var old in _cache.Where(c => c.Value.ExpiresAt <= now).Select(c => c.Key).ToList())
                _cache.TryRemove(old, out _);
            if (_cache.Count >= MaxCached)
                _cache.Clear();
        }
        _cache[path] = poster;
        return new CandidatePosterResult(poster, StatusCodes.Status200OK);

        static CandidatePosterResult Invalid() =>
            CandidatePosterResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid image token.");
    }

    private static string Reference(string path) => "tmdb:" + path;

    private static string ProfileReference(string path) => "tmdb-profile:" + path;

    private static string DiscoverReference(string path) => "tmdb-discover:" + path;
}
