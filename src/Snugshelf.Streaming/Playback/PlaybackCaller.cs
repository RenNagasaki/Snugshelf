using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;

namespace Snugshelf.Streaming.Playback;

/// <summary>
/// The fresh check of the caller before a playback start (D56), shared by <c>decide</c> (<see cref="DecideFlow"/>) and
/// <c>POST /channels/{id}/play</c>: the user exists and is not disabled, the device belongs to the user and
/// <see cref="Device.AccessAllowed"/> holds for the token's <c>iatms</c>; otherwise 401 <c>auth.token_revoked</c>.
/// </summary>
public static class PlaybackCaller
{
    public const string TokenRevoked = "auth.token_revoked";

    public static PlaybackFailure Revoked { get; } = new(401, TokenRevoked, "The sign-in is no longer valid.");

    public static async Task<PlaybackResult<CheckedCaller>> CheckAsync(SnugshelfDbContext db, Guid userId, Guid deviceId, long issuedAtMs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId, cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled || device is null || device.UserId != userId || !Device.AccessAllowed(device.AccessRevokedAt, issuedAtMs))
            return PlaybackResult<CheckedCaller>.Fail(Revoked);
        return PlaybackResult<CheckedCaller>.Ok(new CheckedCaller(user, device));
    }
}

/// <summary>User and device of a caller that passed <see cref="PlaybackCaller.CheckAsync"/>, read without tracking.</summary>
public sealed record CheckedCaller(User User, Device Device);
