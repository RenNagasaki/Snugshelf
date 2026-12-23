using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Core.Problems;

namespace Snugshelf.Metadata.Images;

/// <summary>An answer of <see cref="ProviderImageService.GetAsync"/>: the image with its sniffed type and ETag, or a problem.</summary>
public sealed record ProviderImageResult(byte[]? Bytes, string? ContentType, string? ETag, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ProviderImageResult Fail(int status, string code, string message) => new(null, null, null, status, code, message);

    public static ProviderImageResult Fail(int status, string code, string message, ProblemText? text) => new(null, null, null, status, code, message, text);
}

/// <summary>
/// <c>GET /images/provider/{providerId}/{key}</c> (D169 (9)): the bytes of a provider image key, signed with the reference
/// <c>provider-image:&lt;providerId&gt;:&lt;size&gt;:&lt;key&gt;</c>. Answered only as sniffed JPEG, PNG or WebP of at most
/// <see cref="MaxBytes"/>, else 502; a provider failure answers 502 <c>metadata.provider_unavailable</c>.
/// </summary>
public sealed class ProviderImageService(IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, ProviderImageSources sources)
{
    public const long MaxBytes = 10L * 1024 * 1024;

    public async Task<ProviderImageResult> GetAsync(string providerId, string key, string? size, string? token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providerId);
        ArgumentNullException.ThrowIfNull(key);
        if (!ProviderRules.IsValidId(providerId) || sources.Find(providerId) is not { Sizes.Count: > 0 } images)
            return ProviderImageResult.Fail(StatusCodes.Status404NotFound, ImageService.NotFoundCode, $"No provider '{providerId}' serves images.",
                ProblemText.Of("problems.image.not_found.no_image_provider", ("provider", providerId)));
        if (!ProviderRules.IsValidImageKey(key))
            return ProviderImageResult.Fail(StatusCodes.Status400BadRequest, CandidatePosters.PathInvalidCode, $"The key matches {ProviderRules.ImageKeyPattern}.",
                ProblemText.Of("problems.image.path_invalid.image_key"));
        size ??= images.Sizes[0];
        if (!images.Sizes.Contains(size, StringComparer.Ordinal))
            return ProviderImageResult.Fail(StatusCodes.Status400BadRequest, CandidatePosters.PathInvalidCode,
                $"size is one of {string.Join(", ", images.Sizes)}.", ProblemText.Of("problems.image.path_invalid.size", ("allowed", string.Join(", ", images.Sizes))));
        if (await VerifyAsync(token, ProviderImageUrls.Reference(providerId, size, key), cancellationToken).ConfigureAwait(false) is { } refused)
            return refused;

        byte[]? bytes;
        try
        {
            bytes = await images.GetAsync(key, size, cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException)
        {
            return Unavailable(providerId, "did not deliver the image");
        }
        if (bytes is null)
            return ProviderImageResult.Fail(StatusCodes.Status404NotFound, ImageService.NotFoundCode, "The provider has no such image.");
        if (bytes.LongLength > MaxBytes || Sniff(bytes) is not { } contentType)
            return Unavailable(providerId, "answered no JPEG, PNG or WebP image of at most 10 MiB");
        return new ProviderImageResult(bytes, contentType, ETagOf(providerId, key, size, bytes), StatusCodes.Status200OK);
    }

    /// <summary>The ETag over provider id, key, size and bytes.</summary>
    public static string ETagOf(string providerId, string key, string size, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{providerId}\n{key}\n{size}\n"));
        hash.AppendData(bytes);
        return "\"" + Convert.ToHexStringLower(hash.GetHashAndReset())[..32] + "\"";
    }

    /// <summary>The image type of <paramref name="bytes"/> by its signature: <c>image/jpeg</c>, <c>image/png</c>, <c>image/webp</c>, else <c>null</c>.</summary>
    public static string? Sniff(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xFF, 0xD8, 0xFF, ..])
            return "image/jpeg";
        if (bytes is [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..])
            return "image/png";
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return "image/webp";
        return null;
    }

    private async Task<ProviderImageResult?> VerifyAsync(string? token, string reference, CancellationToken cancellationToken)
    {
        if (signer.ReadImageToken(token) is not { } info)
            return Invalid();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId).Select(u => new { u.TokenGeneration, u.Disabled })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled)
            return Invalid();
        return signer.VerifyProviderImage(token, reference, user.TokenGeneration) switch
        {
            MediaTokenStatus.Valid => null,
            MediaTokenStatus.Expired => ProviderImageResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenExpiredCode,
                "The image token has expired, fetch fresh URLs."),
            _ => Invalid(),
        };

        static ProviderImageResult Invalid() =>
            ProviderImageResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid image token.");
    }

    private static ProviderImageResult Unavailable(string providerId, string what) =>
        ProviderImageResult.Fail(StatusCodes.Status502BadGateway, MetadataRefreshJobHandler.ProviderUnavailableNotice, $"Provider {providerId} {what}.",
            ProblemText.Of("problems.metadata.provider_unavailable.image", ("provider", providerId)));
}
