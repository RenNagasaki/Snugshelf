using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// May a user still see a channel (work package Scope 7)? The user row (disabled = no), the viewer through
/// <see cref="IItemVisibilityCache.GetViewerAsync"/> with the admin flag like <c>ImageService</c>, then
/// <see cref="ILiveTvChannels.GetAsync"/>. The answer is cached per (user, channel) for <c>LiveTv:SegmentSeconds</c> on the
/// schedule clock, expiry only: a viewer who loses access gets 404 from the stream routes within one segment. A denial
/// carries the failure of <see cref="ILiveTvChannels.GetAsync"/>, so its body equals that of an unknown channel. An IPTV
/// viewer (<see cref="LiveSessions.IsIptv"/>) is checked with the key's non-admin view (D138 (1)), also for an admin.
/// </summary>
public sealed class LiveChannelAccess(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    ILiveTvChannels channels,
    LiveSessions sessions,
    SnugshelfSettings settings,
    TimeProvider time)
{
    private const int PruneAbove = 10_000;

    /// <summary>The title <c>LiveTvChannelService</c> gives an unknown or hidden channel.</summary>
    private const string NotFoundMessage = "Channel not found.";

    private readonly ConcurrentDictionary<(Guid UserId, Guid ChannelId, bool NonAdmin), Entry> _cache = new();

    /// <summary>
    /// Succeeds when the user may see the channel; otherwise the 404 of an unknown channel. <paramref name="bypassCache"/>
    /// reads fresh and refreshes the entry (channel removed or narrowed, LIVE_TV "Removed media, edits and access changes").
    /// </summary>
    public ValueTask<LiveTvResult<bool>> CheckAsync(Guid userId, Guid channelId, bool bypassCache, CancellationToken cancellationToken) =>
        CheckAsync(userId, channelId, nonAdmin: false, bypassCache, cancellationToken);

    /// <summary>The check of a stream request of <paramref name="viewerId"/>: an IPTV viewer with the user's non-admin view.</summary>
    public ValueTask<LiveTvResult<bool>> CheckAsync(Guid userId, Guid viewerId, Guid channelId, bool bypassCache, CancellationToken cancellationToken) =>
        CheckAsync(userId, channelId, nonAdmin: sessions.IsIptv(viewerId), bypassCache, cancellationToken);

    private async ValueTask<LiveTvResult<bool>> CheckAsync(Guid userId, Guid channelId, bool nonAdmin, bool bypassCache, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var key = (userId, channelId, nonAdmin);
        if (!bypassCache && _cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
            return cached.Result;
        var result = await LoadAsync(userId, channelId, nonAdmin, cancellationToken).ConfigureAwait(false);
        _cache[key] = new Entry(result, now + TimeSpan.FromSeconds(settings.LiveTv.SegmentSeconds));
        if (_cache.Count > PruneAbove)
        {
            foreach (var (stale, entry) in _cache.Where(e => e.Value.ExpiresAt <= now).ToList())
                _cache.TryRemove(new KeyValuePair<(Guid, Guid, bool), Entry>(stale, entry));
        }
        return result;
    }

    private async Task<LiveTvResult<bool>> LoadAsync(Guid userId, Guid channelId, bool nonAdmin, CancellationToken cancellationToken)
    {
        UserRole? role;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            role = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.Disabled && !u.IsSystem)
                .Select(u => (UserRole?)u.Role).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }
        var viewer = role switch
        {
            null => null,
            _ when nonAdmin => await visibility.GetViewerAsync(userId, allowAdmin: false, cancellationToken).ConfigureAwait(false),
            UserRole.Admin => ItemViewer.Admin(userId),
            _ => await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false),
        };
        if (viewer is null)
            return LiveTvResult<bool>.Fail(404, LiveTvErrors.ChannelNotFound, NotFoundMessage);
        var channel = await channels.GetAsync(viewer, channelId, cancellationToken).ConfigureAwait(false);
        return channel.Succeeded
            ? LiveTvResult<bool>.Ok(true)
            : LiveTvResult<bool>.Fail(channel.Status, channel.Code!, channel.Message ?? NotFoundMessage);
    }

    private sealed record Entry(LiveTvResult<bool> Result, DateTimeOffset ExpiresAt);
}
