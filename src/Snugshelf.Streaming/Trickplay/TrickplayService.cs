using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;

namespace Snugshelf.Streaming.Trickplay;

public enum PreviewOutcome
{
    Ok,
    TokenInvalid,
    TokenExpired,
    NotFound,
}

/// <summary>Ein auszulieferndes Vorschaubild, <see cref="Path"/> nur bei <see cref="PreviewOutcome.Ok"/>.</summary>
public sealed record PreviewFrame(PreviewOutcome Outcome, string? Path = null, DateTimeOffset ExpiresAt = default);

/// <summary>
/// Vorschaubilder ausliefern (D126), wie die Titelmusik (D125): <c>GET /items/{id}/previews</c> signiert je Bild eine URL
/// über <see cref="IMediaUrlSigner.SignProviderImage"/> mit der Referenz <c>trickplay:{versionId}:{n}</c> (Bild-Fenster,
/// gegen die aktuelle <c>TokenGeneration</c>), <c>GET /items/{id}/previews/{n}?st=</c> prüft Token, Generation und
/// <c>VisibleItemsFor</c> (Admins alles) und liefert die Datei der besten Version (<see cref="TrickplayVersions.Best"/>).
/// Ändert sich die beste Version, gelten alte URLs nicht mehr (401, der Client holt neue).
/// </summary>
public sealed class TrickplayService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IMediaUrlSigner signer,
    IItemVisibilityCache visibility,
    IItemKinds kinds,
    TrickplayFiles files)
{
    /// <summary>Signierte relative URLs (zu <c>Http:BaseUrl</c>), leer ohne Bilder oder für Serien und Staffeln. <c>null</c> = nicht sichtbar.</summary>
    public async Task<PreviewsView?> ListAsync(Guid userId, bool isAdmin, Guid itemId, CancellationToken cancellationToken)
    {
        var viewer = isAdmin ? ItemViewer.Admin(userId) : await visibility.GetViewerAsync(userId, allowAdmin: false, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.VisibleItemsFor(viewer).Where(i => i.Id == itemId).Select(i => new { i.Kind })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return null;
        if (!kinds.Has(item.Kind, ItemKindFlags.Progress)
            || await FramesAsync(db, itemId, cancellationToken).ConfigureAwait(false) is not { } frames)
            return new PreviewsView([]);
        var generation = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TokenGeneration)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return new PreviewsView([.. Enumerable.Range(0, frames.Count).Select(n =>
            $"api/v1/items/{itemId}/previews/{n.ToString(CultureInfo.InvariantCulture)}?st={Uri.EscapeDataString(signer.SignProviderImage(userId, generation, Reference(frames.VersionId, n)))}")]);
    }

    public async Task<PreviewFrame> GetAsync(Guid itemId, int index, string? token, CancellationToken cancellationToken)
    {
        if (signer.ReadImageToken(token) is not { } info)
            return new PreviewFrame(PreviewOutcome.TokenInvalid);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == info.UserId)
            .Select(u => new { u.TokenGeneration, u.Disabled, u.Role }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled)
            return new PreviewFrame(PreviewOutcome.TokenInvalid);
        var viewer = user.Role == UserRole.Admin ? ItemViewer.Admin(info.UserId) : await visibility.GetViewerAsync(info.UserId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return new PreviewFrame(PreviewOutcome.TokenInvalid);
        var kind = await db.VisibleItemsFor(viewer).Where(i => i.Id == itemId).Select(i => (ItemKind?)i.Kind)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (kind is not { } found || !kinds.Has(found, ItemKindFlags.Progress)
            || await FramesAsync(db, itemId, cancellationToken).ConfigureAwait(false) is not { } frames || index < 0 || index >= frames.Count)
            return new PreviewFrame(PreviewOutcome.NotFound);
        switch (signer.VerifyProviderImage(token, Reference(frames.VersionId, index), user.TokenGeneration))
        {
            case MediaTokenStatus.Valid:
                break;
            case MediaTokenStatus.Expired:
                return new PreviewFrame(PreviewOutcome.TokenExpired);
            default:
                return new PreviewFrame(PreviewOutcome.TokenInvalid);
        }
        var path = files.FrameOf(frames.VersionId, index);
        return File.Exists(path) ? new PreviewFrame(PreviewOutcome.Ok, path, info.ExpiresAt) : new PreviewFrame(PreviewOutcome.NotFound);
    }

    private async Task<(Guid VersionId, int Count)?> FramesAsync(SnugshelfDbContext db, Guid itemId, CancellationToken cancellationToken)
    {
        var versions = await db.MediaVersions.AsNoTracking().Include(v => v.Files)
            .Where(v => v.ItemId == itemId && v.RemovedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        return TrickplayVersions.Best(versions) is { TrickplayCount: > 0 and var count } best && files.Complete(best.Id, count)
            ? (best.Id, count)
            : null;
    }

    private static string Reference(Guid versionId, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"trickplay:{versionId:N}:{index}");
}
