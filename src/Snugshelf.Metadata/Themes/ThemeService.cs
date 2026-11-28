using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Themes;

/// <summary>Eine auszuliefernde Titelmusik.</summary>
public sealed record ThemeFile(string Path, string ContentType, DateTimeOffset ExpiresAt);

public sealed record ThemeResult(ThemeFile? File, int Status, string? Code = null, string? Message = null)
{
    public static ThemeResult Fail(int status, string code, string message) => new(null, status, code, message);
}

/// <summary>
/// <c>GET /items/{id}/theme?st=</c> (D125): Token wie bei Bildern (Fenster <c>MediaUrlSigner.ImageWindow</c>, gegen die
/// aktuelle <c>TokenGeneration</c>), signiert über die Referenz <c>theme:{id}</c>. Sichtbarkeit wie bei Bildern: Admins
/// alles, User nur über <c>VisibleItemsFor</c>, sonst 404. Server-Einstellung <c>ThemeMusicEnabled</c> aus → 404.
/// </summary>
public sealed class ThemeService(IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, IItemVisibilityCache visibility, ThemeFiles files)
{
    public const string NotFoundCode = "theme.not_found";

    /// <summary>Relativ zu <c>Http:BaseUrl</c>, für den Film bzw. die Serie, die die Titelmusik trägt.</summary>
    public string UrlFor(Guid userId, long tokenGeneration, Guid ownerId) =>
        $"api/v1/items/{ownerId}/theme?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, Reference(ownerId)))}";

    public async Task<ThemeResult> GetAsync(Guid itemId, string? token, CancellationToken cancellationToken)
    {
        if (signer.ReadImageToken(token) is not { } info)
            return Invalid();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId)
            .Select(u => new { u.TokenGeneration, u.Disabled, u.Role }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled)
            return Invalid();
        switch (signer.VerifyProviderImage(token, Reference(itemId), user.TokenGeneration))
        {
            case MediaTokenStatus.Valid:
                break;
            case MediaTokenStatus.Expired:
                return ThemeResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenExpiredCode, "The token has expired, fetch fresh URLs.");
            default:
                return Invalid();
        }
        var viewer = user.Role == UserRole.Admin ? ItemViewer.Admin(info.UserId) : await visibility.GetViewerAsync(info.UserId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return Invalid();
        var enabled = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.ThemeMusicEnabled)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var theme = await db.VisibleItemsFor(viewer).Where(i => i.Id == itemId).Select(i => new { i.ThemeSource, i.ThemePath })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (!enabled || theme?.ThemePath is not { } stored || PathOf(theme.ThemeSource, stored) is not { } path || !File.Exists(path))
            return ThemeResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "No theme for this item.");
        return new ThemeResult(new ThemeFile(path, ThemeFiles.ContentTypeOf(path), info.ExpiresAt), StatusCodes.Status200OK);

        static ThemeResult Invalid() => ThemeResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid token.");
    }

    /// <summary>Spielbar nur lokal oder heruntergeladen, <see cref="ThemeSource.Missing"/> nie.</summary>
    public static bool Playable(ThemeSource? source) => source is ThemeSource.Local or ThemeSource.Downloaded;

    private string? PathOf(ThemeSource? source, string stored) => source switch
    {
        ThemeSource.Local => stored,
        ThemeSource.Downloaded => files.DownloadPath(stored),
        _ => null,
    };

    private static string Reference(Guid itemId) => "theme:" + itemId.ToString("N");
}
