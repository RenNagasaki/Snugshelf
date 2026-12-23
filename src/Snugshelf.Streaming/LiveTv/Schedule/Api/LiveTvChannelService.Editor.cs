using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Data.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// Editor reads (LIVE_TV "Wave 0e additions"): the options of the channel editor and the editor user directory. The
/// directory is open to admins, callers with the effective create right and owners of at least one channel.
/// </summary>
public sealed partial class LiveTvChannelService
{
    public async Task<LiveTvOptionsView> OptionsAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var canCreate = await CreatorRights.CanCreateAsync(db, viewer.UserId, viewer.IsAdmin, cancellationToken).ConfigureAwait(false);
        return new LiveTvOptionsView(
            [.. settings.LiveTv.Profiles.Select(p => new LiveTvProfileView(p.Key, p.Width, p.Height, p.Fps, p.VideoBitrate))],
            DefaultTimeZone(),
            canCreate);
    }

    public async Task<LiveTvResult<IReadOnlyList<LiveTvUserView>>> EditorUsersAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var allowed = viewer.IsAdmin
            || await CreatorRights.CanCreateAsync(db, viewer.UserId, viewer.IsAdmin, cancellationToken).ConfigureAwait(false)
            || await db.Channels.AsNoTracking().AnyAsync(c => c.OwnerUserId == viewer.UserId, cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            return LiveTvResult<IReadOnlyList<LiveTvUserView>>.Fail(StatusCodes.Status403Forbidden, LiveTvErrors.EditForbidden,
                "Only admins, channel creators and channel owners read the user directory.", ProblemText.Of("problems.channel.edit_forbidden.user_directory"));
        }
        var users = await db.Users.AsNoTracking().Where(IsActiveUser).OrderBy(u => u.NameKey)
            .Select(u => new LiveTvUserView(u.Id, u.Name)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return LiveTvResult<IReadOnlyList<LiveTvUserView>>.Ok(users);
    }
}
