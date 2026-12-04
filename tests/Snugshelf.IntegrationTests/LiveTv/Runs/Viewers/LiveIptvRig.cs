using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>An extra <see cref="IPlaybackProgressSink"/> that records every progress the viewer side hands to the sinks.</summary>
public sealed class RecordingProgressSink : IPlaybackProgressSink
{
    private readonly ConcurrentQueue<PlaybackProgress> _received = new();

    public IReadOnlyList<PlaybackProgress> Received => [.. _received];

    public Task OnProgressAsync(PlaybackProgress progress, CancellationToken cancellationToken)
    {
        _received.Enqueue(progress);
        return Task.CompletedTask;
    }
}

/// <summary>IPTV helpers on <see cref="LiveViewerRig"/> (plan <c>m6-iptv</c> T1): the tune-in as the IPTV route calls it, more channels.</summary>
public static class LiveIptvRig
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// <see cref="LiveIptvTuneIn.TuneAsync"/> on the device of <paramref name="tokens"/> with the user's non-admin view, as
    /// the IPTV route builds it for a key principal (D138 (1)); default channel is the rig's.
    /// </summary>
    public static async Task<LiveTvResult<LivePlay>> TuneIptvAsync(this LiveViewerRig rig, AuthTokens tokens, Guid? channelId = null)
    {
        var viewer = (await rig.Host.Service<IItemVisibilityCache>().GetViewerAsync(tokens.UserId, allowAdmin: false, Ct))!;
        var context = new ChannelPlayContext(viewer, tokens.DeviceId, 0, IsRemote: false, channelId ?? rig.ChannelId, new ChannelPlayRequest());
        return await rig.Host.Service<LiveIptvTuneIn>().TuneAsync(context, Ct);
    }

    /// <summary><see cref="TuneIptvAsync"/>, expects success.</summary>
    public static async Task<LivePlay> TuneIptvOkAsync(this LiveViewerRig rig, AuthTokens tokens, Guid? channelId = null)
    {
        var result = await rig.TuneIptvAsync(tokens, channelId);
        Assert.True(result.Succeeded, $"{result.Status} {result.Code}");
        return result.Value!;
    }

    /// <summary>
    /// A copy of the rig's channel under a new id and <paramref name="number"/>: same settings, libraries and materialized
    /// programs, no blocks (the programs already cover the rig's horizon).
    /// </summary>
    public static async Task<Guid> AddChannelCopyAsync(this LiveViewerRig rig, int number)
    {
        await using var db = await rig.Host.DbAsync(Ct);
        var source = await db.Channels.AsNoTracking().SingleAsync(c => c.Id == rig.ChannelId, Ct);
        var copy = new Channel
        {
            Number = number, Name = $"{source.Name} {number}", OwnerUserId = source.OwnerUserId, Visibility = source.Visibility,
            Playback = source.Playback, Seed = source.Seed, Epoch = source.Epoch, TimeZone = source.TimeZone, ProfileKey = source.ProfileKey,
            LowProfileKey = source.LowProfileKey, AgeRating = source.AgeRating, HasUnrated = source.HasUnrated, RatingStale = source.RatingStale,
            CreatedAt = source.CreatedAt, UpdatedAt = source.UpdatedAt,
        };
        db.Channels.Add(copy);
        foreach (var library in await db.ChannelLibraries.AsNoTracking().Where(l => l.ChannelId == rig.ChannelId).ToListAsync(Ct))
            db.ChannelLibraries.Add(new ChannelLibrary { ChannelId = copy.Id, LibraryId = library.LibraryId, IsClipLibrary = library.IsClipLibrary });
        foreach (var program in await db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == rig.ChannelId).ToListAsync(Ct))
        {
            db.ChannelPrograms.Add(new ChannelProgram
            {
                ChannelId = copy.Id, StartsAt = program.StartsAt, EndsAt = program.EndsAt, ItemId = program.ItemId, MediaVersionId = program.MediaVersionId,
                InPointTicks = program.InPointTicks, OutPointTicks = program.OutPointTicks, Role = program.Role, GroupId = program.GroupId, Title = program.Title,
            });
        }
        await db.SaveChangesAsync(Ct);
        return copy.Id;
    }

    /// <summary>The open session rows of a device.</summary>
    public static async Task<List<PlaybackSession>> OpenSessionsOfDeviceAsync(this LiveViewerRig rig, Guid deviceId)
    {
        await rig.Host.Service<IPlaybackWriteBuffer>().FlushAsync(Ct);
        await using var db = await rig.Host.DbAsync(Ct);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.DeviceId == deviceId && s.EndedAt == null).ToListAsync(Ct);
    }
}
