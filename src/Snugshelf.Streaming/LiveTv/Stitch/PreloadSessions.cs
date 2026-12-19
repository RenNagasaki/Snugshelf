using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.LiveTv.Stitch;

/// <summary>
/// <see cref="IPreloadSessions"/> on top of <see cref="ISessionTransitions"/> (D-4). The anchor <c>preloadFor</c> must be the
/// caller's open <c>Normal</c> session on the same device and channel. When the anchor ends between this check and the open,
/// the preload opens without a current session and its first progress promotes it (accepted race).
/// </summary>
public sealed class PreloadSessions(IDbContextFactory<SnugshelfDbContext> contexts, ISessionTransitions transitions) : IPreloadSessions
{
    public async Task<PlaybackResult<SessionStarted>> StartPreloadedAsync(PlaybackStart start, Guid channelId, Guid preloadFor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var anchor = await db.PlaybackSessions.AsNoTracking().Where(s => s.Id == preloadFor)
                .Select(s => new { s.UserId, s.DeviceId, s.EndedAt, s.Role, s.ChannelId })
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (anchor is null || anchor.EndedAt is not null || anchor.UserId != start.UserId || anchor.DeviceId != start.DeviceId
                || anchor.Role != PlaybackSessionRole.Normal || anchor.ChannelId != channelId)
                return Invalid();
        }
        return await transitions.OpenAsync(new SessionOpen(start, PlaybackSessionRole.Preloaded, SessionReplacement.PreloadedOfDevice, channelId),
            cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> PromoteAsync(Guid sessionId, CancellationToken cancellationToken) => transitions.PromoteAsync(sessionId, cancellationToken);

    private static PlaybackResult<SessionStarted> Invalid() => PlaybackResult<SessionStarted>.Fail(StatusCodes.Status409Conflict, PlaybackErrors.PreloadInvalid,
        "preloadFor must be the open session of this device on the same channel.");
}
