using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// <c>youtube-video</c> in the notification box (D164 (5)), resolved at read time with the recipient's link: title =
/// video title, details <c>videoId</c>, <c>channelId</c>, <c>channelTitle</c>, <c>thumbUrl</c>. A video YouTube no
/// longer knows is left out (retention deletes the row). When YouTube cannot be asked (quota, <c>needs-relink</c>, no
/// link, network) the entry stays with title <c>null</c> and only <c>videoId</c> and <c>channelId</c>: clients show the
/// generic "new video from a subscribed channel".
/// </summary>
public sealed class YouTubeVideoDetails(YouTubeLiveData live) : INotificationDetailSource
{
    public const string VideoId = "videoId";
    public const string ChannelId = "channelId";
    public const string ChannelTitle = "channelTitle";
    public const string ThumbUrl = "thumbUrl";

    public string Kind => NotificationKinds.YouTubeVideo;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<UserNotification> rows,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        var payloads = rows.ToDictionary(r => r.Id, r => Payload(r.PayloadJson));
        var videoIds = payloads.Values.Select(p => p.VideoId).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var lookup = videoIds.Count == 0 ? null : await live.VideosAsync(viewer.UserId, videoIds, cancellationToken).ConfigureAwait(false);
        var result = new Dictionary<Guid, NotificationDetail>();
        foreach (var row in rows)
        {
            var (videoId, channelId) = payloads[row.Id];
            if (videoId is null)
                continue;
            if (lookup is { IsOk: true, Value: { } answer })
            {
                if (!answer.Found.TryGetValue(videoId, out var video))
                    continue;
                result[row.Id] = new NotificationDetail(video.Title, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [VideoId] = video.VideoId,
                    [ChannelId] = video.ChannelId,
                    [ChannelTitle] = video.ChannelTitle,
                    [ThumbUrl] = YouTubeApi.ThumbnailUrl(video.VideoId),
                });
                continue;
            }
            var generic = new Dictionary<string, string>(StringComparer.Ordinal) { [VideoId] = videoId };
            if (channelId is not null)
                generic[ChannelId] = channelId;
            result[row.Id] = new NotificationDetail(null, generic);
        }
        return result;
    }

    private static (string? VideoId, string? ChannelId) Payload(string payload)
    {
        try
        {
            var node = JsonNode.Parse(payload);
            return (Text(node?[YouTubeFeedsJob.PayloadVideoId], YouTubeIds.IsVideoId), Text(node?[YouTubeFeedsJob.PayloadChannelId], YouTubeIds.IsChannelId));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? Text(JsonNode? node, Func<string?, bool> valid) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && valid(text) ? text : null;
}
