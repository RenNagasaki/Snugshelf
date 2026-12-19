using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Data;

namespace Snugshelf.Server.Avatars;

/// <summary>Result of an upload or delete: the new avatar URL (<c>null</c> after a delete), or an error code.</summary>
public sealed record AvatarUploadResult(string? AvatarUrl, string? ErrorCode)
{
    public static AvatarUploadResult Ok(string? url) => new(url, null);

    public static AvatarUploadResult Fail(string code) => new(null, code);
}

/// <summary>A stored avatar or logo file to serve.</summary>
public sealed record AvatarFile(string Path, string ContentType);

/// <summary>
/// The own avatar (D155): <c>PUT</c>/<c>DELETE /users/me/avatar</c> and the anonymous signed <c>GET</c>. The new file is
/// stored before the row changes; the row only moves from the value read before (conditional update, retried), and
/// the replaced file is deleted after that commit. A file left by a lost race is an orphan for the housekeeping step.
/// </summary>
public sealed class UserAvatarService(IDbContextFactory<SnugshelfDbContext> contexts, IAvatarStore store, UserAvatarUrls urls)
{
    /// <summary>Error code of a caller whose user row is gone or disabled (the token outlived it).</summary>
    public const string SignedOut = Http.ProblemCodes.TokenRevoked;

    private const int Attempts = 3;

    public async Task<AvatarUploadResult> SetOwnAsync(Guid userId, Stream content, AvatarCrop? crop, CancellationToken cancellationToken)
    {
        var saved = await store.SaveAsync(new AvatarTarget(AvatarTargetKind.User, userId), content, crop, cancellationToken).ConfigureAwait(false);
        if (saved.FileName is not { } file)
            return AvatarUploadResult.Fail(saved.ErrorCode!);
        if (await ReplaceAsync(userId, file, cancellationToken).ConfigureAwait(false) is { } error)
        {
            store.Delete(file);
            return AvatarUploadResult.Fail(error);
        }
        return AvatarUploadResult.Ok(urls.For(userId, file));
    }

    public async Task<AvatarUploadResult> DeleteOwnAsync(Guid userId, CancellationToken cancellationToken) =>
        await ReplaceAsync(userId, null, cancellationToken).ConfigureAwait(false) is { } error ? AvatarUploadResult.Fail(error) : AvatarUploadResult.Ok(null);

    /// <summary>The file behind a signed URL of <see cref="UserAvatarUrls"/>: current version and valid token, otherwise <c>null</c>.</summary>
    public async Task<AvatarFile?> OpenAsync(Guid userId, string? version, string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(version) || string.IsNullOrEmpty(token))
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var file = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem).Select(u => u.AvatarFile)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (file is null || AvatarFileNames.Version(file) != version || !urls.Verify(token, userId, file)
            || store.Resolve(file) is not { } path)
            return null;
        return new AvatarFile(path, AvatarFileNames.ContentType(file)!);
    }

    /// <summary><c>null</c> when stored; <see cref="SignedOut"/> without an active user, <see cref="AvatarErrors.Busy"/> after lost races.</summary>
    private async Task<string?> ReplaceAsync(Guid userId, string? file, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var row = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem && !u.Disabled)
                .Select(u => new { u.AvatarFile }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (row is null)
                return SignedOut;
            var old = row.AvatarFile;
            var updated = await db.Users.Where(u => u.Id == userId && u.AvatarFile == old)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.AvatarFile, file), cancellationToken).ConfigureAwait(false);
            if (updated == 1)
            {
                if (old is not null && old != file)
                    store.Delete(old);
                return null;
            }
        }
        return AvatarErrors.Busy;
    }
}
