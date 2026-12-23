using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Core.Problems;

namespace Snugshelf.Metadata.Themes;

/// <summary>Eine auszuliefernde Titelmusik.</summary>
public sealed record ThemeFile(string Path, string ContentType, DateTimeOffset ExpiresAt);

public sealed record ThemeResult(ThemeFile? File, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ThemeResult Fail(int status, string code, string message) => new(null, status, code, message);

    public static ThemeResult Fail(int status, string code, string message, ProblemText? text) => new(null, status, code, message, text);
}

/// <summary>
/// <c>GET /items/{id}/theme?st=</c> (D125, D162): Token wie bei Bildern (Fenster <c>MediaUrlSigner.ImageWindow</c>, gegen die
/// aktuelle <c>TokenGeneration</c>), signiert über die Referenz <c>theme:{id}</c>. Sichtbarkeit wie bei Bildern: Admins
/// alles, User nur über <c>VisibleItemsFor</c>, sonst 404. Server-Einstellung <c>ThemeMusicEnabled</c> aus → 404. The
/// variant is selected for the token's user at request time (<see cref="ThemeSelection"/> with the user's
/// <see cref="ItemViewerContext"/>); <see cref="UrlFor"/> appends <c>v</c> of the selected row for cache busting.
/// </summary>
public sealed class ThemeService(
    IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, IItemVisibilityCache visibility, ThemeFiles files,
    IThemeSourceProvider sources)
{
    public const string NotFoundCode = "theme.not_found";

    /// <summary>
    /// Relative to <c>Http:BaseUrl</c>, for the movie or show that carries the theme; with <paramref name="variant"/>
    /// the query ends in <c>&amp;v=&lt;themeId&gt;-&lt;UpdatedAt unix ms&gt;</c>.
    /// </summary>
    public string UrlFor(Guid userId, long tokenGeneration, Guid ownerId, ItemTheme? variant = null)
    {
        var url = $"api/v1/items/{ownerId}/theme?st={Uri.EscapeDataString(signer.SignProviderImage(userId, tokenGeneration, Reference(ownerId)))}";
        return variant is null ? url : url + "&v=" + Version(variant);
    }

    /// <summary>The cache-busting value of a theme row: its id and the time of its last change.</summary>
    public static string Version(ItemTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return theme.Id.ToString("N") + "-" + theme.UpdatedAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The variant <paramref name="viewer"/> hears per owner (movie or show id to its original language); the source step of
    /// <see cref="ThemeSelection"/> follows the current source order.
    /// </summary>
    public async Task<Dictionary<Guid, ItemTheme>> SelectedAsync(
        SnugshelfDbContext db, IReadOnlyDictionary<Guid, string?> owners, ItemViewerContext viewer, CancellationToken cancellationToken)
    {
        var order = (await sources.SourcesAsync(cancellationToken).ConfigureAwait(false)).Select(s => s.Name).ToList();
        return await ThemeRows.SelectedAsync(db, owners, viewer, order, cancellationToken).ConfigureAwait(false);
    }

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
        var owner = enabled
            ? await db.VisibleItemsFor(viewer).Where(i => i.Id == itemId).Select(i => new { i.Id, i.OriginalLanguage })
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : null;
        ItemTheme? theme = null;
        if (owner is not null)
        {
            var context = await ItemViewerContexts.LoadAsync(db, info.UserId, cancellationToken).ConfigureAwait(false);
            theme = (await SelectedAsync(db, new Dictionary<Guid, string?> { [owner.Id] = owner.OriginalLanguage }, context, cancellationToken)
                .ConfigureAwait(false)).GetValueOrDefault(owner.Id);
        }
        if (theme is null || PathOf(theme.State, theme.Path) is not { } path || !File.Exists(path))
            return ThemeResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "No theme for this item.");
        return new ThemeResult(new ThemeFile(path, ThemeFiles.ContentTypeOf(path), info.ExpiresAt), StatusCodes.Status200OK);

        static ThemeResult Invalid() => ThemeResult.Fail(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "Missing or invalid token.");
    }

    /// <summary>Spielbar nur lokal oder heruntergeladen, <see cref="ThemeState.Missing"/> nie.</summary>
    public static bool Playable(ThemeState? state) => state is ThemeState.Local or ThemeState.Downloaded;

    private string? PathOf(ThemeState state, string stored) => state switch
    {
        ThemeState.Local => stored,
        ThemeState.Downloaded => files.DownloadPath(stored),
        _ => null,
    };

    private static string Reference(Guid itemId) => "theme:" + itemId.ToString("N");
}
