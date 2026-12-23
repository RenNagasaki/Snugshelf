using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// The read side (LIVE_TV "API"): <c>now</c> reads materialized rows only (channel with audience, the row at <c>at</c>, the
/// row after it) and never builds; the channel list and the guide fold programs into groups (<see cref="ProgramGroups"/>).
/// Group ids grow with time within a channel (the engine continues from the largest kept one), so the next group is the
/// smallest larger id.
/// </summary>
public sealed partial class LiveTvChannelService
{
    public static readonly TimeSpan MaxGuideWindow = TimeSpan.FromHours(24);

    /// <summary>How far ahead the channel list looks for the next group.</summary>
    private static readonly TimeSpan NextLookahead = TimeSpan.FromHours(24);

    public async Task<LiveTvResult<NowView>> NowAsync(ItemViewer viewer, Guid channelId, DateTimeOffset? at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var now = time.GetUtcNow();
        var point = at?.ToUniversalTime() ?? now;
        ProgramView? current;
        ProgramView? next = null;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (Gate<NowView>(viewer, row, edit: false) is { } failure)
                return failure;
            current = await db.ChannelPrograms.AsNoTracking()
                .Where(p => p.ChannelId == channelId && p.StartsAt <= point && p.EndsAt > point)
                .OrderByDescending(p => p.StartsAt)
                .Select(p => new ProgramView(p.Id, p.ItemId, p.Title, p.Role, p.StartsAt, p.EndsAt,
                    p.InPointTicks / TimeSpan.TicksPerMillisecond, p.OutPointTicks / TimeSpan.TicksPerMillisecond))
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (current is not null)
            {
                var end = current.EndsAt;
                next = await db.ChannelPrograms.AsNoTracking()
                    .Where(p => p.ChannelId == channelId && p.StartsAt >= end)
                    .OrderBy(p => p.StartsAt)
                    .Select(p => new ProgramView(p.Id, p.ItemId, p.Title, p.Role, p.StartsAt, p.EndsAt,
                        p.InPointTicks / TimeSpan.TicksPerMillisecond, p.OutPointTicks / TimeSpan.TicksPerMillisecond))
                    .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        if (current is null)
        {
            if (point >= now && point <= now.AddHours(settings.LiveTv.HorizonHours))
                await RequestAsync(new ChannelScheduleRequest(channelId, ChannelScheduleOperation.Extend), cancellationToken).ConfigureAwait(false);
            return LiveTvResult<NowView>.Fail(StatusCodes.Status503ServiceUnavailable, LiveTvErrors.SchedulePending,
                "No program at that time yet; the schedule is being built.");
        }
        return LiveTvResult<NowView>.Ok(new NowView(now, current, (long)(point - current.StartsAt).TotalMilliseconds, next));
    }

    public async Task<IReadOnlyList<ChannelSummary>> ListAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var channels = await VisibleAsync(db, viewer, null, cancellationToken).ConfigureAwait(false);
        if (channels.Count == 0)
            return [];
        var ids = channels.Select(c => c.Channel.Id).ToList();

        var currentGroups = new Dictionary<Guid, long>();
        var laterGroups = new List<ProgramGroupKey>();
        var until = now + NextLookahead;
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            foreach (var row in await db.ChannelPrograms.AsNoTracking().Where(p => chunk.Contains(p.ChannelId) && p.StartsAt <= now && p.EndsAt > now)
                .Select(p => new { p.ChannelId, p.GroupId }).ToListAsync(cancellationToken).ConfigureAwait(false))
                currentGroups[row.ChannelId] = row.GroupId;
            laterGroups.AddRange((await db.ChannelPrograms.AsNoTracking().Where(p => chunk.Contains(p.ChannelId) && p.StartsAt > now && p.StartsAt <= until)
                .Select(p => new { p.ChannelId, p.GroupId }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(r => new ProgramGroupKey(r.ChannelId, r.GroupId)));
        }
        var laterByChannel = laterGroups.ToLookup(k => k.ChannelId, k => k.GroupId);
        var nextGroups = new Dictionary<Guid, long>();
        foreach (var id in ids)
        {
            var later = laterByChannel[id].Where(g => !currentGroups.TryGetValue(id, out var current) || g > current).ToList();
            if (later.Count > 0)
                nextGroups[id] = later.Min();
        }
        var folded = await ProgramGroups.LoadAsync(db,
            [.. currentGroups.Select(c => new ProgramGroupKey(c.Key, c.Value)), .. nextGroups.Select(n => new ProgramGroupKey(n.Key, n.Value))],
            cancellationToken).ConfigureAwait(false);
        var generation = channels.Any(c => c.Channel.LogoHash is not null)
            ? await GenerationAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false)
            : 0;

        return [.. channels.OrderBy(c => c.Channel.Number).Select(c => new ChannelSummary(c.Channel.Id, c.Channel.Number, c.Channel.Name,
            LogoUrl(viewer, generation, c.Channel), c.Channel.AgeRating,
            currentGroups.TryGetValue(c.Channel.Id, out var current) ? folded.GetValueOrDefault(new ProgramGroupKey(c.Channel.Id, current)) : null,
            nextGroups.TryGetValue(c.Channel.Id, out var next) ? folded.GetValueOrDefault(new ProgramGroupKey(c.Channel.Id, next)) : null,
            CanEdit(viewer, c.Channel.OwnerUserId)))];
    }

    public async Task<LiveTvResult<IReadOnlyList<GuideChannel>>> GuideAsync(ItemViewer viewer, DateTimeOffset from, DateTimeOffset to,
        IReadOnlyCollection<Guid>? channelIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (to <= from || to - from > MaxGuideWindow)
        {
            return LiveTvFields.Fail<IReadOnlyList<GuideChannel>>(StatusCodes.Status400BadRequest, LiveTvFields.RequestInvalid, "to",
                "The window must end after it starts and span at most 24 hours.",
                ProblemText.Of("problems.request.invalid.livetv_guide_window", ("hours", (int)MaxGuideWindow.TotalHours)));
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var channels = await VisibleAsync(db, viewer, channelIds, cancellationToken).ConfigureAwait(false);
        var keys = new List<ProgramGroupKey>();
        foreach (var chunk in channels.Select(c => c.Channel.Id).Chunk(ChunkSize))
        {
            keys.AddRange((await db.ChannelPrograms.AsNoTracking().Where(p => chunk.Contains(p.ChannelId) && p.StartsAt < to && p.EndsAt > from)
                .Select(p => new { p.ChannelId, p.GroupId }).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(r => new ProgramGroupKey(r.ChannelId, r.GroupId)));
        }
        var folded = await ProgramGroups.LoadAsync(db, keys, cancellationToken).ConfigureAwait(false);
        var byChannel = folded.ToLookup(f => f.Key.ChannelId, f => f.Value);
        var generation = channels.Any(c => c.Channel.LogoHash is not null)
            ? await GenerationAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false)
            : 0;
        return LiveTvResult<IReadOnlyList<GuideChannel>>.Ok([.. channels.OrderBy(c => c.Channel.Number).Select(c => new GuideChannel(c.Channel.Id,
            c.Channel.Number, c.Channel.Name, LogoUrl(viewer, generation, c.Channel), [.. byChannel[c.Channel.Id].OrderBy(p => p.StartsAt)]))]);
    }

    /// <summary>Channels the viewer may see, all or only <paramref name="channelIds"/> (one query per 500 ids).</summary>
    private async Task<IReadOnlyList<ChannelWithAudience>> VisibleAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyCollection<Guid>? channelIds,
        CancellationToken cancellationToken)
    {
        var rows = new List<ChannelWithAudience>();
        if (channelIds is null)
        {
            rows.AddRange(await audiences.LoadChannelsAsync(db, db.Channels, cancellationToken).ConfigureAwait(false));
        }
        else
        {
            foreach (var chunk in channelIds.Distinct().Chunk(ChunkSize))
                rows.AddRange(await audiences.LoadChannelsAsync(db, db.Channels.Where(c => chunk.Contains(c.Id)), cancellationToken).ConfigureAwait(false));
        }
        return [.. rows.Where(r => ChannelAccess.CanSee(viewer, r.Audience))];
    }

    private string? LogoUrl(ItemViewer viewer, long generation, Snugshelf.Core.Entities.Channel channel) =>
        channel.LogoHash is { } hash ? logos.UrlFor(viewer.UserId, generation, channel.Id, hash) : null;
}
