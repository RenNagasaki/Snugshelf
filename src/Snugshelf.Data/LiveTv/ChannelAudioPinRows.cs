using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Data.LiveTv;

/// <summary>Read side of <c>ChannelAudioPin</c> for the playback modes (D143): one query per 500 item ids.</summary>
public static class ChannelAudioPinRows
{
    private const int ChunkSize = 500;

    /// <summary>The pins of <paramref name="channelId"/> on <paramref name="itemIds"/>, by item id; items without a pin are missing.</summary>
    public static async Task<IReadOnlyDictionary<Guid, AudioPinRef>> ForItemsAsync(SnugshelfDbContext db, Guid channelId,
        IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        var result = new Dictionary<Guid, AudioPinRef>();
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            var rows = await db.ChannelAudioPins.AsNoTracking().Where(p => p.ChannelId == channelId && chunk.Contains(p.ItemId))
                .Select(p => new { p.ItemId, p.StreamIndex, p.Language, p.Title, p.Channels })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
                result[row.ItemId] = new AudioPinRef(row.StreamIndex, row.Language, row.Title, row.Channels);
        }
        return result;
    }
}
