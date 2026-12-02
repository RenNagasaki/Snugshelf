using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Schedule.Audience;

/// <summary>A channel row (not tracked) with its audience snapshot, read in one query.</summary>
public sealed record ChannelWithAudience(Snugshelf.Core.Entities.Channel Channel, ChannelAudience Audience);

/// <summary>
/// Builds <see cref="ChannelAudience"/> snapshots (members, non-clip <c>ChannelLibrary</c> ids, rating fields, stale flag)
/// in one query per call and chunk of ids: one projection with the channel row, no split query, never <c>db.Items</c>.
/// Callers pass their own context, so a snapshot can be taken inside their transaction.
/// </summary>
public sealed class ChannelAudienceLoader
{
    private const int ChunkSize = 500;

    /// <summary>Channel rows with their audience for every channel of <paramref name="channels"/> (one query).</summary>
    public async Task<IReadOnlyList<ChannelWithAudience>> LoadChannelsAsync(SnugshelfDbContext db, IQueryable<Snugshelf.Core.Entities.Channel> channels,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(channels);
        var rows = await channels.AsNoTracking()
            .Select(c => new
            {
                Channel = c,
                Members = db.ChannelMembers.Where(m => m.ChannelId == c.Id).Select(m => m.UserId).ToList(),
                Libraries = db.ChannelLibraries.Where(l => l.ChannelId == c.Id && !l.IsClipLibrary).Select(l => l.LibraryId).ToList(),
            })
            .AsSingleQuery()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(r => new ChannelWithAudience(r.Channel, new ChannelAudience(
            r.Channel.OwnerUserId, r.Channel.Visibility, r.Members.ToHashSet(), r.Channel.AgeRating, r.Channel.HasUnrated,
            r.Channel.RatingStale, r.Libraries.ToHashSet())))];
    }

    /// <summary>The channel with its audience, null when it does not exist.</summary>
    public async Task<ChannelWithAudience?> LoadChannelAsync(SnugshelfDbContext db, Guid channelId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await LoadChannelsAsync(db, db.Channels.Where(c => c.Id == channelId), cancellationToken).ConfigureAwait(false);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>The audience of one channel, null when it does not exist.</summary>
    public async Task<ChannelAudience?> LoadAsync(SnugshelfDbContext db, Guid channelId, CancellationToken cancellationToken) =>
        (await LoadChannelAsync(db, channelId, cancellationToken).ConfigureAwait(false))?.Audience;

    /// <summary>Audiences by channel id; unknown ids are missing from the result. One query per 500 ids.</summary>
    public async Task<IReadOnlyDictionary<Guid, ChannelAudience>> LoadAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> channelIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(channelIds);
        var result = new Dictionary<Guid, ChannelAudience>();
        foreach (var chunk in channelIds.Distinct().Chunk(ChunkSize))
        {
            foreach (var row in await LoadChannelsAsync(db, db.Channels.Where(c => chunk.Contains(c.Id)), cancellationToken).ConfigureAwait(false))
                result[row.Channel.Id] = row.Audience;
        }
        return result;
    }
}
