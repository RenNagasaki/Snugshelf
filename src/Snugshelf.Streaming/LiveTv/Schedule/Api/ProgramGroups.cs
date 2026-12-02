using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>A group of one channel (group ids are per channel).</summary>
public readonly record struct ProgramGroupKey(Guid ChannelId, long GroupId);

/// <summary>Start, end and smallest program id of a group.</summary>
public sealed record ProgramGroupBounds(ProgramGroupKey Key, long FirstId, DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary>A content program of a group, the part folding needs.</summary>
public sealed record ProgramGroupContent(ProgramGroupKey Key, long Id, Guid? ItemId, string Title, DateTimeOffset StartsAt,
    long InPointTicks, long OutPointTicks);

/// <summary>
/// Folds the programs of a group (one content item with its fillers, same <c>GroupId</c>) into one <see cref="ProgramView"/>
/// for <c>GET /channels</c> and <c>GET /guide</c> (LIVE_TV "Schedule build rules", guide): id, item and title of the first
/// content program (its title already is the entry's <c>CustomTitle</c> or the item title), start and end of the whole
/// group, in point of the first and out point of the last content program. A padding-only group folds to role
/// <c>Fallback</c> without item and with an empty title.
/// </summary>
public static class ProgramGroups
{
    private const int ChunkSize = 500;

    public static ProgramView Fold(ProgramGroupBounds bounds, IReadOnlyList<ProgramGroupContent> content)
    {
        ArgumentNullException.ThrowIfNull(bounds);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Count == 0)
            return new ProgramView(bounds.FirstId, null, "", ProgramRole.Fallback, bounds.StartsAt, bounds.EndsAt, 0, 0);
        var ordered = content.OrderBy(c => c.StartsAt).ToList();
        var first = ordered[0];
        return new ProgramView(first.Id, first.ItemId, first.Title, ProgramRole.Content, bounds.StartsAt, bounds.EndsAt,
            first.InPointTicks / TimeSpan.TicksPerMillisecond, ordered[^1].OutPointTicks / TimeSpan.TicksPerMillisecond);
    }

    /// <summary>
    /// The folded groups for <paramref name="keys"/>: per chunk of 500 groups one aggregate query (start, end, first id)
    /// and one query for the content programs. Unknown groups are missing from the result.
    /// </summary>
    public static async Task<IReadOnlyDictionary<ProgramGroupKey, ProgramView>> LoadAsync(SnugshelfDbContext db,
        IReadOnlyCollection<ProgramGroupKey> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(keys);
        var result = new Dictionary<ProgramGroupKey, ProgramView>();
        foreach (var chunk in keys.Distinct().Chunk(ChunkSize))
        {
            var wanted = chunk.ToHashSet();
            var channelIds = chunk.Select(k => k.ChannelId).Distinct().ToList();
            var groupIds = chunk.Select(k => k.GroupId).Distinct().ToList();
            var programs = db.ChannelPrograms.AsNoTracking().Where(p => channelIds.Contains(p.ChannelId) && groupIds.Contains(p.GroupId));
            var bounds = await programs
                .GroupBy(p => new { p.ChannelId, p.GroupId })
                .Select(g => new { g.Key.ChannelId, g.Key.GroupId, FirstId = g.Min(p => p.Id), StartsAt = g.Min(p => p.StartsAt), EndsAt = g.Max(p => p.EndsAt) })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var content = await programs.Where(p => p.Role == ProgramRole.Content)
                .Select(p => new { p.ChannelId, p.GroupId, p.Id, p.ItemId, p.Title, p.StartsAt, p.InPointTicks, p.OutPointTicks })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var contentByGroup = content
                .Select(c => new ProgramGroupContent(new ProgramGroupKey(c.ChannelId, c.GroupId), c.Id, c.ItemId, c.Title, c.StartsAt, c.InPointTicks, c.OutPointTicks))
                .ToLookup(c => c.Key);
            foreach (var row in bounds)
            {
                var key = new ProgramGroupKey(row.ChannelId, row.GroupId);
                if (wanted.Contains(key))
                    result[key] = Fold(new ProgramGroupBounds(key, row.FirstId, row.StartsAt, row.EndsAt), [.. contentByGroup[key]]);
            }
        }
        return result;
    }
}
