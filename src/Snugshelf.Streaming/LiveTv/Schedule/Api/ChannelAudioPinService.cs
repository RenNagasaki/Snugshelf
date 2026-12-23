using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.LiveTv;
using Snugshelf.Streaming.LiveTv.Schedule.Audience;
using Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// <see cref="IChannelAudioPins"/> (D143, work package Scope 4): the channel goes through
/// <see cref="LiveTvChannelService.Gate"/> with the edit right, items only through <c>VisibleItemsFor(viewer)</c>, versions
/// and tracks through <see cref="MediaParts"/> and <see cref="ChannelAudioRule"/>. Writes run under <c>channel:{id}</c>
/// and publish <c>updated</c> only when a row changed; a pin never requests a rebuild.
/// </summary>
public sealed class ChannelAudioPinService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IJobLock locks,
    ChannelAudienceLoader audiences,
    ChannelEvents events,
    IItemKinds kinds,
    TimeProvider time) : IChannelAudioPins
{
    private const int ChunkSize = 500;

    public async Task<LiveTvResult<ChannelAudioPinList>> ListAsync(ItemViewer viewer, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (LiveTvChannelService.Gate<ChannelAudioPinList>(viewer, row, edit: true) is { } failure)
            return failure;
        var pins = await db.ChannelAudioPins.AsNoTracking().Where(p => p.ChannelId == channelId)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = await ItemsAsync(db, viewer, [.. pins.Select(p => p.ItemId)], cancellationToken).ConfigureAwait(false);
        var versions = await VersionsAsync(db, items.Keys, cancellationToken).ConfigureAwait(false);
        return LiveTvResult<ChannelAudioPinList>.Ok(new ChannelAudioPinList([.. pins.Select(p => items.TryGetValue(p.ItemId, out var item)
            ? new ChannelAudioPinView(p.ItemId, item.GuideTitle, false, p.StreamIndex, p.Language, p.Title, p.Channels,
                Matched(versions[p.ItemId], AudioPinRef.From(p)))
            : new ChannelAudioPinView(p.ItemId, null, true, p.StreamIndex, p.Language, p.Title, p.Channels, null))]));
    }

    public async Task<LiveTvResult<ChannelAudioTracks>> TracksAsync(ItemViewer viewer, Guid channelId, Guid itemId, Guid? mediaVersionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
        if (LiveTvChannelService.Gate<ChannelAudioTracks>(viewer, row, edit: true) is { } failure)
            return failure;
        if (await MediaAsync(db, viewer, itemId, cancellationToken).ConfigureAwait(false) is not { } media)
            return ItemNotFound();
        if (media.Version(mediaVersionId) is not { } version)
            return VersionInvalid();
        var pins = await ChannelAudioPinRows.ForItemsAsync(db, channelId, [itemId], cancellationToken).ConfigureAwait(false);
        return LiveTvResult<ChannelAudioTracks>.Ok(Tracks(media, version, pins.GetValueOrDefault(itemId), row!.Channel.AudioLanguage));
    }

    public async Task<LiveTvResult<ChannelAudioTracks>> PutAsync(ItemViewer viewer, Guid channelId, Guid itemId, ChannelAudioPinInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ChannelWithAudience row;
        ChannelAudioTracks tracks;
        bool changed;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var loaded = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (LiveTvChannelService.Gate<ChannelAudioTracks>(viewer, loaded, edit: true) is { } failure)
                return failure;
            row = loaded!;
            if (await MediaAsync(db, viewer, itemId, cancellationToken).ConfigureAwait(false) is not { } media)
                return ItemNotFound();
            if (media.Version(input?.MediaVersionId) is not { } version)
                return VersionInvalid();
            var stream = input?.StreamIndex is { } index ? ChannelAudioRule.Candidates(version).FirstOrDefault(c => c.Index == index) : null;
            if (stream is null)
            {
                return LiveTvFields.Fail<ChannelAudioTracks>(StatusCodes.Status400BadRequest, LiveTvFields.RequestInvalid, "streamIndex",
                    "Not an embedded audio track of the version.", ProblemText.Of("problems.request.invalid.livetv_audio_stream"));
            }
            var pin = AudioPinRef.Of(stream);

            await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
                var existing = await db.ChannelAudioPins.SingleOrDefaultAsync(p => p.ChannelId == channelId && p.ItemId == itemId, cancellationToken)
                    .ConfigureAwait(false);
                if (existing is null)
                {
                    if (await db.ChannelAudioPins.CountAsync(p => p.ChannelId == channelId, cancellationToken).ConfigureAwait(false) >= ChannelAudioPin.MaxPerChannel)
                    {
                        return LiveTvResult<ChannelAudioTracks>.Fail(StatusCodes.Status409Conflict, LiveTvErrors.AudioPinsFull,
                            $"A channel pins the audio track of at most {ChannelAudioPin.MaxPerChannel} items.",
                            ProblemText.Of("problems.channel.audio_pins_full.limit", ("max", ChannelAudioPin.MaxPerChannel)));
                    }
                    db.ChannelAudioPins.Add(new ChannelAudioPin
                    {
                        ChannelId = channelId,
                        ItemId = itemId,
                        StreamIndex = pin.StreamIndex,
                        Language = pin.Language,
                        Title = pin.Title,
                        Channels = pin.Channels,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                    changed = true;
                }
                else
                {
                    changed = AudioPinRef.From(existing) != pin;
                    if (changed)
                    {
                        existing.StreamIndex = pin.StreamIndex;
                        existing.Language = pin.Language;
                        existing.Title = pin.Title;
                        existing.Channels = pin.Channels;
                        existing.UpdatedAt = now;
                    }
                }
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            tracks = Tracks(media, version, pin, row.Channel.AudioLanguage);
        }
        if (changed)
            events.Updated(channelId, row.Audience, row.Audience);
        return LiveTvResult<ChannelAudioTracks>.Ok(tracks);
    }

    public async Task<LiveTvResult<bool>> DeleteAsync(ItemViewer viewer, Guid channelId, Guid itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ChannelWithAudience row;
        int deleted;
        await using (await locks.AcquireAsync(JobLockKeys.Channel(channelId), cancellationToken).ConfigureAwait(false))
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var loaded = await audiences.LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false);
            if (LiveTvChannelService.Gate<bool>(viewer, loaded, edit: true) is { } failure)
                return failure;
            row = loaded!;
            deleted = await db.ChannelAudioPins.Where(p => p.ChannelId == channelId && p.ItemId == itemId)
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (deleted > 0)
            events.Updated(channelId, row.Audience, row.Audience);
        return LiveTvResult<bool>.Ok(true, StatusCodes.Status204NoContent);
    }

    /// <summary>The pin resolves on every playable version; an item without one counts as unmatched.</summary>
    private static bool Matched(IEnumerable<MediaVersion> versions, AudioPinRef pin)
    {
        var playable = versions.Where(MediaParts.Playable).ToList();
        return playable.Count > 0 && playable.All(v => ChannelAudioRule.Resolve(ChannelAudioRule.Candidates(v), pin) is not null);
    }

    private static ChannelAudioTracks Tracks(ItemMedia media, MediaVersion version, AudioPinRef? pin, string? channelLanguage)
    {
        var candidates = ChannelAudioRule.Candidates(version);
        return new ChannelAudioTracks(media.ItemId, media.GuideTitle, version.Id,
            [.. media.Playable.Select(v => new ChannelAudioVersion(v.Id, v.Id == media.Default.Id, v.Width, v.Height, v.Runtime?.Ticks))],
            [.. ChannelAudioRule.Streams(version).Select(s => new ChannelAudioTrack(s.Index, s.Language, s.Title, s.Channels, s.Codec, s.IsDefault))],
            pin is null ? null : ChannelAudioRule.Resolve(candidates, pin)?.Index,
            ChannelAudioRule.Choose(candidates, null, channelLanguage)?.Index);
    }

    /// <summary>A visible item of a playable role (D165) with its playable versions; <c>null</c> otherwise.</summary>
    private async Task<ItemMedia?> MediaAsync(SnugshelfDbContext db, ItemViewer viewer, Guid itemId, CancellationToken cancellationToken)
    {
        var items = await ItemsAsync(db, viewer, [itemId], cancellationToken).ConfigureAwait(false);
        if (!items.TryGetValue(itemId, out var item) || item.Role?.IsPlayable() != true)
            return null;
        var versions = (await VersionsAsync(db, [itemId], cancellationToken).ConfigureAwait(false))[itemId].ToList();
        var playable = versions.Where(MediaParts.Playable).OrderByDescending(v => v.Height ?? 0).ThenBy(v => v.Id).ToList();
        if (playable.Count == 0 || MediaParts.DefaultVersion(versions) is not { } defaultVersion)
            return null;
        return new ItemMedia(itemId, item.GuideTitle, playable, defaultVersion);
    }

    /// <summary>Visible items by id with role and guide title (<see cref="FillerRules.DefaultTitle(ItemKindRole?, string, string?, int?, int?)"/>).</summary>
    private async Task<Dictionary<Guid, ItemTitle>> ItemsAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ItemTitle>();
        var visible = db.VisibleItemsFor(viewer);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            var rows = await (from i in visible
                              join s in visible on i.ParentId equals (Guid?)s.Id into seasons
                              from s in seasons.DefaultIfEmpty()
                              join sh in visible on s.ParentId equals (Guid?)sh.Id into shows
                              from sh in shows.DefaultIfEmpty()
                              where chunk.Contains(i.Id)
                              select new
                              {
                                  i.Id,
                                  i.Kind,
                                  i.Title,
                                  ShowTitle = entries.Contains(i.Kind) ? sh.Title : null,
                                  Season = entries.Contains(i.Kind) ? s.IndexNumber ?? i.ParentIndexNumber : null,
                                  Episode = entries.Contains(i.Kind) ? i.IndexNumber : null,
                              })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                var role = kinds.RoleOf(row.Kind);
                result[row.Id] = new ItemTitle(role, FillerRules.DefaultTitle(role, row.Title, row.ShowTitle, row.Season, row.Episode));
            }
        }
        return result;
    }

    /// <summary>Versions that are not removed, with files and streams, by item id.</summary>
    private static async Task<ILookup<Guid, MediaVersion>> VersionsAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var versions = new List<MediaVersion>();
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            versions.AddRange(await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
                .Where(v => chunk.Contains(v.ItemId) && v.RemovedAt == null)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        return versions.ToLookup(v => v.ItemId);
    }

    private static LiveTvResult<ChannelAudioTracks> ItemNotFound() =>
        LiveTvResult<ChannelAudioTracks>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");

    private static LiveTvResult<ChannelAudioTracks> VersionInvalid() =>
        LiveTvFields.Fail<ChannelAudioTracks>(StatusCodes.Status400BadRequest, LiveTvFields.RequestInvalid, "mediaVersionId",
            "Not a playable version of the item.", ProblemText.Of("problems.request.invalid.livetv_audio_version"));

    private sealed record ItemTitle(ItemKindRole? Role, string GuideTitle);

    private sealed record ItemMedia(Guid ItemId, string GuideTitle, IReadOnlyList<MediaVersion> Playable, MediaVersion Default)
    {
        /// <summary>The requested playable version, the default without a request, <c>null</c> for an unknown id.</summary>
        public MediaVersion? Version(Guid? requested) =>
            requested is { } id ? Playable.FirstOrDefault(v => v.Id == id) : Default;
    }
}
