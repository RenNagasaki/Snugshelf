using System.ComponentModel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Core.Problems;

namespace Snugshelf.Metadata.Images;

/// <summary>Eine auszuliefernde Bilddatei samt Cache-Angaben.</summary>
public sealed record ImageFile(string Path, string ContentType, string ETag, DateTimeOffset ExpiresAt);

public sealed record ImageResult(ImageFile? File, int Status, string? Code = null, string? Message = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    public static ImageResult Fail(int status, string code, string message) => new(null, status, code, message);

    public static ImageResult Fail(int status, string code, string message, ProblemText? text) => new(null, status, code, message, text);
}

public sealed record SignedImage(
    Guid Id,
    string Url,
    [property: Description("End of validity of url: the end of the image window after the one it was signed in (D17); fetch fresh URLs before it.")]
    DateTimeOffset ExpiresAt);

/// <summary>
/// <c>GET /images/{id}</c> mit Bild-Token <c>st</c> statt Header (D17) und <c>POST /images/sign</c>. Prüft das Token gegen
/// die aktuelle <c>TokenGeneration</c> des Users und bei jedem Abruf die Sichtbarkeit: Admins alles (auch Bilder entfernter
/// Items), User über den Sichtbarkeits-Cache im Speicher (Sicht je User aus <see cref="IItemVisibilityCache"/>, Eintrag je
/// Item aus <see cref="ItemVisibilityIndex"/>, D66 Punkt 7), ohne Unterabfrage auf die Items.
/// </summary>
public sealed class ImageService(
    IDbContextFactory<SnugshelfDbContext> contexts, IMediaUrlSigner signer, ImageStore store, IItemVisibilityCache visibility, ItemVisibilityIndex items)
{
    public const string TokenInvalidCode = "media.token_invalid";
    public const string TokenExpiredCode = "media.token_expired";
    public const string NotFoundCode = "image.not_found";
    public const string FormatInvalidCode = "image.format_invalid";
    public const string WidthInvalidCode = "image.width_invalid";

    /// <summary>At most this many distinct ids per <c>POST /images/sign</c> (D157 (7)).</summary>
    public const int MaxSignIds = 500;

    /// <summary>More than <see cref="MaxSignIds"/> distinct ids: the caller answers 400 before any DB access.</summary>
    public static bool TooManyToSign(IReadOnlyList<Guid> imageIds)
    {
        ArgumentNullException.ThrowIfNull(imageIds);
        return imageIds.Count > MaxSignIds && imageIds.Distinct().Skip(MaxSignIds).Any();
    }

    public async Task<ImageResult> GetAsync(Guid imageId, string? token, int? width, string? format, CancellationToken cancellationToken)
    {
        if (ImageRequests.Invalid(width, format, out var chosen) is { } invalid)
            return invalid;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var (user, failure) = await ImageRequests.UserAsync(db, signer, token, generation => signer.VerifyImage(token, imageId, generation), cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
            return failure!;

        var viewer = user.Role == UserRole.Admin ? ItemViewer.Admin(user.UserId) : await visibility.GetViewerAsync(user.UserId, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return ImageRequests.Invalid();
        var image = await db.ItemImages.AsNoTracking().Where(i => i.Id == imageId).Select(i => new { i.ItemId, i.Path })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (image is null || !await VisibleAsync(viewer, image.ItemId, cancellationToken).ConfigureAwait(false))
            return ImageResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Image not found.");
        var path = image.Path;
        var normalized = ImageStore.NormalizeWidth(width);
        var file = await store.GetSizedAsync(path, normalized, chosen, cancellationToken).ConfigureAwait(false);
        if (file is null)
            return ImageResult.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Image not found.");
        var etag = $"\"{imageId:N}-{System.IO.Path.GetFileName(path)}-{normalized}-{chosen.ToString().ToLowerInvariant()}\"";
        return new ImageResult(new ImageFile(file, ImageRequests.ContentType(chosen), etag, user.ExpiresAt), StatusCodes.Status200OK);
    }

    /// <summary>Frische URLs für sichtbare Bilder (Apps mit Offline-Cache). Unbekannte und unsichtbare IDs fehlen in der Antwort.</summary>
    public async Task<IReadOnlyList<SignedImage>> SignAsync(Guid userId, bool isAdmin, IReadOnlyList<Guid> imageIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imageIds);
        if (TooManyToSign(imageIds))
            throw new ArgumentException($"At most {MaxSignIds} distinct image ids.", nameof(imageIds));
        var ids = imageIds.Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var generation = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (long?)u.TokenGeneration)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (generation is null)
            return [];
        var viewer = isAdmin ? ItemViewer.Admin(userId) : await visibility.GetViewerAsync(userId, allowAdmin: false, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return [];
        var found = await db.ItemImages.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.ItemId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var visible = found.Select(i => i.Id).ToList();
        if (!viewer.IsAdmin)
        {
            var entries = await items.GetManyAsync([.. found.Select(i => i.ItemId)], cancellationToken).ConfigureAwait(false);
            visible = [.. found.Where(i => entries[i.ItemId].VisibleTo(viewer)).Select(i => i.Id)];
        }
        return [.. visible.Select(id => Signed(userId, generation.Value, id))];
    }

    private SignedImage Signed(Guid userId, long generation, Guid imageId)
    {
        var token = signer.SignImage(userId, generation, imageId);
        return new SignedImage(imageId, $"api/v1/images/{imageId}?st={Uri.EscapeDataString(token)}", signer.ReadImageToken(token)!.ExpiresAt);
    }

    /// <summary>Admins sehen alles (auch Bilder entfernter Items), User nach dem Eintrag des Items im Cache.</summary>
    private async ValueTask<bool> VisibleAsync(ItemViewer viewer, Guid itemId, CancellationToken cancellationToken) =>
        viewer.IsAdmin || (await items.GetAsync(itemId, cancellationToken).ConfigureAwait(false)).VisibleTo(viewer);
}
