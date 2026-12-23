using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Stitch;

/// <summary>The item of a program reached through a channel, for <c>decide</c> with <c>channelId</c> (D-2).</summary>
public interface IChannelProgramItems
{
    /// <summary>
    /// 404 <c>channel.not_found</c> (unknown or not visible, the body of every live TV route), 404 <c>item.not_found</c> (no
    /// program of the item in the decide window, or the item is removed).
    /// </summary>
    Task<PlaybackResult<ChannelProgramItem>> FindAsync(ItemViewer viewer, Guid channelId, Guid itemId, CancellationToken cancellationToken);
}

/// <summary>The item of a program with the program's version, the channel's track fields and the channel's audio pin of the item (D143).</summary>
public sealed record ChannelProgramItem(Guid ItemId, ItemKind Kind, Guid? ParentId, Guid? MediaVersionId, long ProgramId,
    string? ChannelAudioLanguage, ChannelSubtitleRule ChannelSubtitleRule, string? ChannelSubtitleLanguage, AudioPinRef? AudioPin);

/// <summary>
/// <see cref="IChannelProgramItems"/>: the one direct item reader that answers a user (row in <c>ItemVisibilityTests</c>,
/// LIVE_TV "Wave 0d additions"). The channel is checked through <see cref="ILiveTvChannels.GetAsync"/>, only an item of a
/// program in the decide window (<see cref="StitchRules.InDecideWindow"/>) is reachable, removed items are not.
/// </summary>
public sealed class ChannelProgramItems(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ILiveTvChannels channels,
    SnugshelfSettings settings,
    TimeProvider time) : IChannelProgramItems
{
    public async Task<PlaybackResult<ChannelProgramItem>> FindAsync(ItemViewer viewer, Guid channelId, Guid itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var channel = await channels.GetAsync(viewer, channelId, cancellationToken).ConfigureAwait(false);
        if (!channel.Succeeded)
            return PlaybackResult<ChannelProgramItem>.Fail(new PlaybackFailure(channel.Status, channel.Code!, channel.Message ?? "", channel.Text, channel.Fields));
        var view = channel.Value!;

        var now = time.GetUtcNow();
        var (from, until) = StitchRules.DecideWindow(now, settings.LiveTv.PreloadLeadSeconds, settings.Playback.StreamIdleHours);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var programs = await db.ChannelPrograms.AsNoTracking()
            .Where(p => p.ChannelId == channelId && p.ItemId == itemId && p.StartsAt <= until && p.EndsAt > from)
            .Select(p => new { p.Id, p.StartsAt, p.EndsAt, p.MediaVersionId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var program = programs.Where(p => p.StartsAt <= now && p.EndsAt > now).OrderByDescending(p => p.StartsAt).FirstOrDefault()
            ?? programs.Where(p => p.StartsAt >= now).OrderBy(p => p.StartsAt).FirstOrDefault()
            ?? programs.OrderByDescending(p => p.StartsAt).FirstOrDefault();
        if (program is null)
            return NotFound();

        var item = await db.Items.AsNoTracking().Where(i => i.Id == itemId && i.RemovedAt == null)
            .Select(i => new { i.Kind, i.ParentId }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return NotFound();
        var pins = await ChannelAudioPinRows.ForItemsAsync(db, channelId, [itemId], cancellationToken).ConfigureAwait(false);
        return PlaybackResult<ChannelProgramItem>.Ok(new ChannelProgramItem(itemId, item.Kind, item.ParentId, program.MediaVersionId, program.Id,
            view.AudioLanguage, view.SubtitleRule, view.SubtitleLanguage, pins.GetValueOrDefault(itemId)));
    }

    private static PlaybackResult<ChannelProgramItem> NotFound() =>
        PlaybackResult<ChannelProgramItem>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
}
