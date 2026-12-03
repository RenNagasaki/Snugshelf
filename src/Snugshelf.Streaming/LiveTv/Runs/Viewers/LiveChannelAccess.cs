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
/// carries the failure of <see cref="ILiveTvChannels.GetAsync"/>, so its body equals that of an unknown channel.
/// </summary>
public sealed class LiveChannelAccess(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    ILiveTvChannels channels,
    SnugshelfSettings settings,
    TimeProvider time)
{
    private const int PruneAbove = 10_000;

    /// <summary>The title <c>LiveTvChannelService</c> gives an unknown or hidden channel.</summary>
    private const string NotFoundMessage = "Channel not found.";

    private readonly ConcurrentDictionary<(Guid UserId, Guid ChannelId), Entry> _cache = new();

    /// <summary>
    /// Succeeds when the user may see the channel; otherwise the 404 of an unknown channel. <paramref name="bypassCache"/>
    /// reads fresh and refreshes the entry (channel removed or narrowed, LIVE_TV "Removed media, edits and access changes").
    /// </summary>
    public async ValueTask<LiveTvResult<bool>> CheckAsync(Guid userId, Guid channelId, bool bypassCache, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (!bypassCache && _cache.TryGetValue((userId, channelId), out var cached) && cached.ExpiresAt > now)
            return cached.Result;
        var result = await LoadAsync(userId, channelId, cancellationToken).ConfigureAwait(false);
        _cache[(userId, channelId)] = new Entry(result, now + TimeSpan.FromSeconds(settings.LiveTv.SegmentSeconds));
        if (_cache.Count > PruneAbove)
        {
            foreach (var (key, entry) in _cache.Where(e => e.Value.ExpiresAt <= now).ToList())
                _cache.TryRemove(new KeyValuePair<(Guid, Guid), Entry>(key, entry));
        }
        return result;
    }

    private async Task<LiveTvResult<bool>> LoadAsync(Guid userId, Guid channelId, CancellationToken cancellationToken)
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
