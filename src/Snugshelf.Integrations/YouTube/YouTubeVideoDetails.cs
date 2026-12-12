using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// <c>youtube-video</c> in the notification box: title = video title, details <c>videoId</c>, <c>channelId</c>,
/// <c>channelTitle</c>, <c>thumbUrl</c>; the target library is the YouTube library. A row whose video is gone is left
/// out (the retention step deletes it).
/// </summary>
public sealed class YouTubeVideoDetails : INotificationDetailSource
{
    public const string VideoId = "videoId";
    public const string ChannelId = "channelId";
    public const string ChannelTitle = "channelTitle";
    public const string ThumbUrl = "thumbUrl";

    public string Kind => NotificationKinds.YouTubeVideo;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rows);
        var videoIds = rows.Select(r => VideoOf(r.PayloadJson)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var videos = await (from v in db.YouTubeVideos.AsNoTracking()
                            join c in db.YouTubeChannels.AsNoTracking() on v.YouTubeChannelId equals c.Id
                            where videoIds.Contains(v.VideoId)
                            select new { v.VideoId, v.Title, v.ThumbUrl, c.ChannelId, ChannelTitle = c.Title })
            .ToDictionaryAsync(v => v.VideoId, StringComparer.Ordinal, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var row in rows)
        {
            if (VideoOf(row.PayloadJson) is not { } id || !videos.TryGetValue(id, out var video))
                continue;
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [VideoId] = video.VideoId,
                [ChannelId] = video.ChannelId,
                [ChannelTitle] = video.ChannelTitle,
            };
            if (video.ThumbUrl is { } thumb)
                details[ThumbUrl] = thumb;
            result[row.Id] = new NotificationDetail(video.Title, details);
        }
        return result;
    }

    private static string? VideoOf(string payload)
    {
        try
        {
            return JsonNode.Parse(payload)?[YouTubeFeedStore.PayloadVideoId] is JsonValue value && value.TryGetValue<string>(out var id) ? id : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
