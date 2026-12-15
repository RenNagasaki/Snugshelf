using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Images;

/// <summary>The signed-in user behind a valid image token <c>st</c>.</summary>
public sealed record ImageTokenUser(Guid UserId, UserRole Role, DateTimeOffset ExpiresAt);

/// <summary>Checks shared by the routes that serve files of the image cache (<c>/images/{id}</c>, person photos).</summary>
internal static class ImageRequests
{
    /// <summary>Output format for <paramref name="format"/>, or the 400 answer for a bad width or format.</summary>
    public static ImageResult? Invalid(int? width, string? format, out ImageOutputFormat output)
    {
        output = ImageOutputFormat.Webp;
        if (width is <= 0 or > 10000)
            return ImageResult.Fail(StatusCodes.Status400BadRequest, ImageService.WidthInvalidCode, "w is one of 160, 320, 640, 1280, 1920 (other values round up).");
        // AVIF kann ImageSharp nicht schreiben: Wer avif verlangt, bekommt WebP (Content-Type sagt es).
        ImageOutputFormat? parsed = format?.Trim().ToLowerInvariant() switch
        {
            null or "" or "webp" or "avif" => ImageOutputFormat.Webp,
            "jpeg" or "jpg" => ImageOutputFormat.Jpeg,
            _ => null,
        };
        if (parsed is not { } chosen)
            return ImageResult.Fail(StatusCodes.Status400BadRequest, ImageService.FormatInvalidCode, "format is webp, jpeg or avif.");
        output = chosen;
        return null;
    }

    /// <summary>
    /// The user of <paramref name="token"/> when it is readable, the user exists, is not disabled and
    /// <paramref name="verify"/> accepts the token for the user's current <c>TokenGeneration</c>; otherwise the 401 answer.
    /// </summary>
    public static async Task<(ImageTokenUser? User, ImageResult? Failure)> UserAsync(
        SnugshelfDbContext db, IMediaUrlSigner signer, string? token, Func<long, MediaTokenStatus> verify, CancellationToken cancellationToken)
    {
        if (signer.ReadImageToken(token) is not { } info)
            return (null, Invalid());
        var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId)
            .Select(u => new { u.TokenGeneration, u.Disabled, u.Role }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled)
            return (null, Invalid());
        return verify(user.TokenGeneration) switch
        {
            MediaTokenStatus.Valid => (new ImageTokenUser(info.UserId, user.Role, info.ExpiresAt), null),
            MediaTokenStatus.Expired => (null, ImageResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenExpiredCode,
                "The image token has expired, fetch fresh URLs.")),
            _ => (null, Invalid()),
        };
    }

    public static ImageResult Invalid() =>
        ImageResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid image token.");

    public static string ContentType(ImageOutputFormat format) => format == ImageOutputFormat.Jpeg ? "image/jpeg" : "image/webp";
}
