using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>Loads the inputs of <see cref="ChannelAccess.CanCreate"/> (the one rule) for a caller.</summary>
internal static class CreatorRight
{
    public static async Task<bool> CanCreateAsync(SnugshelfDbContext db, ItemViewer viewer, CancellationToken cancellationToken)
    {
        if (viewer.IsAdmin)
            return ChannelAccess.CanCreate(isAdmin: true, canCreateChannels: false, LiveTvCreators.Admins);
        var creators = await db.ServerSettings.AsNoTracking().Select(s => (LiveTvCreators?)s.LiveTvCreators)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? LiveTvCreators.Admins;
        var allowed = await db.Users.AsNoTracking().Where(u => u.Id == viewer.UserId && !u.Disabled && !u.IsSystem)
            .Select(u => u.CanCreateChannels).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return ChannelAccess.CanCreate(isAdmin: false, allowed, creators);
    }
}
