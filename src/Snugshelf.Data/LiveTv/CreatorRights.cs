using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Data.LiveTv;

/// <summary>
/// Loads the inputs of <see cref="ChannelAccess.CanCreate"/> (the one rule) for a caller: the server setting
/// <c>LiveTvCreators</c> and the user's <c>CanCreateChannels</c>. Used by the channel, filler preset and clip APIs.
/// </summary>
public static class CreatorRights
{
    public static async Task<bool> CanCreateAsync(SnugshelfDbContext db, Guid userId, bool isAdmin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (isAdmin)
            return ChannelAccess.CanCreate(isAdmin: true, canCreateChannels: false, LiveTvCreators.Admins);
        var creators = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId)
            .Select(s => (LiveTvCreators?)s.LiveTvCreators).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? LiveTvCreators.Admins;
        var allowed = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.Disabled && !u.IsSystem)
            .Select(u => u.CanCreateChannels).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return ChannelAccess.CanCreate(isAdmin: false, allowed, creators);
    }
}
